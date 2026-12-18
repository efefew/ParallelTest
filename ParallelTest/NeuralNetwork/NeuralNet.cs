using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace NeuralNetwork
{
    public sealed class NeuralNet : IDisposable
    {
        private readonly ILayer[] _layers;
        private readonly int _baseSeed;
        private readonly double _gpuWorkloadRatio;
        private long _optimizerStep;

        private ExecutionDevice _device;
        private GpuNeuralEngine _gpuEngine;
        private bool _gpuUnavailable;
        private bool _gpuWeightsDirty;

        public int InputSize { get; }
        public int OutputSize => _layers[_layers.Length - 1].OutputSize;
        public int LayerCount => _layers.Length;
        public ExecutionDevice Device => _device;

        public string ActiveBackendInfo
        {
            get
            {
                if (_device == ExecutionDevice.None)
                    return "None (1 поток CPU)";
                if (_device == ExecutionDevice.CPU)
                    return $"CPU ({Environment.ProcessorCount} потоков)";

                EnsureGpuInitialized();
                if (_gpuEngine != null)
                {
                    return _device == ExecutionDevice.GPU
                        ? $"GPU ({_gpuEngine.AcceleratorName})"
                        : $"CPU + GPU ({_gpuEngine.AcceleratorName} [{_gpuWorkloadRatio:P0}] + {Environment.ProcessorCount} ядер CPU)";
                }

                return "CPU Fallback (GPU недоступен)";
            }
        }

        internal NeuralNet(
            int inputSize,
            ILayer[] layers,
            ExecutionDevice device = ExecutionDevice.CPU,
            int seed = 42,
            double gpuWorkloadRatio = 0.7)
        {
            if (inputSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(inputSize));
            if (layers == null || layers.Length == 0)
                throw new ArgumentException("Network must contain at least one layer.", nameof(layers));

            InputSize = inputSize;
            _layers = layers;
            _device = device;
            _baseSeed = seed;
            _gpuWorkloadRatio = gpuWorkloadRatio;
        }

        public void SetExecutionDevice(ExecutionDevice device)
        {
            EnsureHostWeightsUpToDate();
            _device = device;
            if (device == ExecutionDevice.GPU || device == ExecutionDevice.CpuAndGpu)
            {
                EnsureGpuInitialized();
            }
        }

        private void EnsureHostWeightsUpToDate()
        {
            if (_gpuWeightsDirty && _gpuEngine != null)
            {
                _gpuEngine.SyncWeightsToHost(GetDenseLayers());
                _gpuWeightsDirty = false;
            }
        }

        private bool CanUseGpuForDense()
        {
            if (_device != ExecutionDevice.GPU && _device != ExecutionDevice.CpuAndGpu)
                return false;

            EnsureGpuInitialized();
            if (_gpuEngine == null)
                return false;

            for (int i = 0; i < _layers.Length; i++)
            {
                if (!(_layers[i] is DenseLayer))
                    return false;
            }
            return true;
        }

        private void EnsureGpuInitialized()
        {
            if (_gpuEngine != null || _gpuUnavailable)
                return;

            try
            {
                _gpuEngine = new GpuNeuralEngine();
            }
            catch
            {
                _gpuUnavailable = true;
            }
        }

        private DenseLayer[] GetDenseLayers()
        {
            DenseLayer[] dense = new DenseLayer[_layers.Length];
            for (int i = 0; i < _layers.Length; i++)
                dense[i] = (DenseLayer)_layers[i];
            return dense;
        }

        public double[] Predict(double[] input)
        {
            if (input == null)
                throw new ArgumentNullException(nameof(input));
            if (input.Length != InputSize)
                throw new ArgumentException($"Expected input size {InputSize}, got {input.Length}.", nameof(input));

            EnsureHostWeightsUpToDate();

            bool useCpuParallel = _device == ExecutionDevice.CPU || _device == ExecutionDevice.CpuAndGpu;
            double[] current = input;
            for (int i = 0; i < _layers.Length; i++)
            {
                current = _layers[i].Forward(current, useCpuParallel, isTraining: false);
            }
            return current;
        }

        public double[][] PredictBatch(double[][] inputs, Action<int, int> onProgress = null)
        {
            if (inputs == null)
                throw new ArgumentNullException(nameof(inputs));

            int total = inputs.Length;
            if (total == 0)
                return Array.Empty<double[]>();

            if (_device == ExecutionDevice.GPU && CanUseGpuForDense())
            {
                return PredictBatchOnGpuChunked(inputs, onProgress);
            }

            if (_device == ExecutionDevice.CpuAndGpu && total >= 64 && CanUseGpuForDense())
            {
                EnsureHostWeightsUpToDate();

                int gpuCount = Math.Max(1, Math.Min(total - 1, (int)(total * _gpuWorkloadRatio)));
                int cpuCount = total - gpuCount;

                double[][] gpuInputs = new double[gpuCount][];
                double[][] cpuInputs = new double[cpuCount][];
                Array.Copy(inputs, 0, gpuInputs, 0, gpuCount);
                Array.Copy(inputs, gpuCount, cpuInputs, 0, cpuCount);

                int completedTotal = 0;
                double[][] gpuResults = null;
                double[][] cpuResults = null;

                Task gpuTask = Task.Run(() =>
                {
                    int lastReported = 0;
                    gpuResults = PredictBatchOnGpuChunked(gpuInputs, (cur, _) =>
                    {
                        int delta = cur - lastReported;
                        lastReported = cur;
                        if (delta > 0 && onProgress != null)
                        {
                            int overall = Interlocked.Add(ref completedTotal, delta);
                            onProgress(overall, total);
                        }
                    });
                });

                Task cpuTask = Task.Run(() =>
                {
                    cpuResults = PredictBatchOnCpu(
                        cpuInputs,
                        parallel: true,
                        onProgress: (cur, _) =>
                        {
                            int overall = Interlocked.Increment(ref completedTotal);
                            if (onProgress != null && ((overall & 0x3FF) == 0 || overall == total))
                            {
                                onProgress(overall, total);
                            }
                        },
                        notifyEveryItem: true);
                });

                Task.WaitAll(gpuTask, cpuTask);

                double[][] combined = new double[total][];
                Array.Copy(gpuResults, 0, combined, 0, gpuCount);
                Array.Copy(cpuResults, 0, combined, gpuCount, cpuCount);
                onProgress?.Invoke(total, total);
                return combined;
            }

            EnsureHostWeightsUpToDate();
            bool useParallelCpu = _device == ExecutionDevice.CPU || _device == ExecutionDevice.CpuAndGpu;
            return PredictBatchOnCpu(inputs, useParallelCpu, onProgress);
        }

        private double[][] PredictBatchOnGpuChunked(double[][] inputs, Action<int, int> onProgress)
        {
            int total = inputs.Length;
            double[][] results = new double[total][];
            DenseLayer[] denseLayers = GetDenseLayers();

            const int gpuChunkSize = 32768;
            for (int start = 0; start < total; start += gpuChunkSize)
            {
                int count = Math.Min(gpuChunkSize, total - start);
                double[][] chunk = new double[count][];
                Array.Copy(inputs, start, chunk, 0, count);

                double[][] chunkOut = _gpuEngine.ForwardDenseChain(chunk, denseLayers);
                Array.Copy(chunkOut, 0, results, start, count);

                onProgress?.Invoke(start + count, total);
            }

            return results;
        }

        private double[][] PredictBatchOnCpu(
            double[][] inputs,
            bool parallel,
            Action<int, int> onProgress,
            bool notifyEveryItem = false)
        {
            int total = inputs.Length;
            double[][] outputs = new double[total][];

            if (parallel && total > 1)
            {
                int localCompleted = 0;
                Parallel.For(0, total, i =>
                {
                    outputs[i] = Predict(inputs[i]);

                    if (onProgress != null)
                    {
                        int current = Interlocked.Increment(ref localCompleted);
                        if (notifyEveryItem || (current & 0x3FF) == 0 || current == total)
                        {
                            onProgress(current, total);
                        }
                    }
                });
            }
            else
            {
                for (int i = 0; i < total; i++)
                {
                    outputs[i] = Predict(inputs[i]);
                    if (onProgress != null && (notifyEveryItem || ((i + 1) & 0x3FF) == 0 || i + 1 == total))
                    {
                        onProgress(i + 1, total);
                    }
                }
            }

            return outputs;
        }

        public double TrainStep(
            double[][] batchInputs,
            double[][] batchTargets,
            double learningRate,
            OptimizerType optimizer = OptimizerType.Adam,
            double beta1 = 0.9,
            double beta2 = 0.999,
            double epsilon = 1e-8,
            double weightDecay = 0.0)
        {
            if (batchInputs == null)
                throw new ArgumentNullException(nameof(batchInputs));
            if (batchTargets == null)
                throw new ArgumentNullException(nameof(batchTargets));
            if (batchInputs.Length == 0 || batchInputs.Length != batchTargets.Length)
                throw new ArgumentException("Batch inputs and targets must be non-empty and have equal length.");

            int batchSize = batchInputs.Length;
            int outSize = OutputSize;

            if (_device == ExecutionDevice.GPU && CanUseGpuForDense())
            {
                _optimizerStep++;
                double loss = _gpuEngine.TrainBatchOnGpu(
                    batchInputs,
                    batchTargets,
                    GetDenseLayers(),
                    learningRate,
                    optimizer,
                    beta1,
                    beta2,
                    epsilon,
                    weightDecay);
                _gpuWeightsDirty = true;
                return loss;
            }

            if (_device == ExecutionDevice.CpuAndGpu && batchSize >= 64 && CanUseGpuForDense())
            {
                EnsureHostWeightsUpToDate();

                int gpuCount = Math.Max(1, Math.Min(batchSize - 1, (int)(batchSize * _gpuWorkloadRatio)));
                int cpuCount = batchSize - gpuCount;

                double[][] gpuX = new double[gpuCount][];
                double[][] gpuY = new double[gpuCount][];
                Array.Copy(batchInputs, 0, gpuX, 0, gpuCount);
                Array.Copy(batchTargets, 0, gpuY, 0, gpuCount);

                object syncLock = new object();
                long stepSeedBase = (_optimizerStep + 1) * 1000003L + _baseSeed;
                double gpuLoss = 0.0;
                double cpuLoss = 0.0;

                Task gpuTask = Task.Run(() =>
                {
                    gpuLoss = _gpuEngine.TrainBatchOnGpu(
                        gpuX,
                        gpuY,
                        GetDenseLayers(),
                        learningRate * ((double)gpuCount / batchSize),
                        optimizer,
                        beta1,
                        beta2,
                        epsilon,
                        weightDecay);
                });

                Task cpuTask = Task.Run(() =>
                {
                    Parallel.For(
                        gpuCount,
                        batchSize,
                        () => 0.0,
                        (b, state, localLoss) =>
                        {
                            Random sampleRng = new Random(unchecked((int)(stepSeedBase + b)));
                            localLoss += ComputeSampleGradients(batchInputs[b], batchTargets[b], outSize, syncLock, sampleRng);
                            return localLoss;
                        },
                        localLoss =>
                        {
                            lock (syncLock)
                            {
                                cpuLoss += localLoss;
                            }
                        });
                });

                Task.WaitAll(gpuTask, cpuTask);

                _optimizerStep++;
                DenseLayer[] denseLayers = GetDenseLayers();

                _gpuEngine.SyncWeightsToHost(denseLayers);

                for (int l = 0; l < _layers.Length; l++)
                {
                    _layers[l].ApplyGradients(
                        learningRate: learningRate * ((double)cpuCount / batchSize),
                        batchSize: cpuCount,
                        optimizer: optimizer,
                        timeStep: _optimizerStep,
                        beta1: beta1,
                        beta2: beta2,
                        epsilon: epsilon,
                        weightDecay: weightDecay);
                }

                _gpuEngine.ResetOptimizerState();
                _gpuWeightsDirty = false;

                double totalSampleLoss = gpuLoss * (gpuCount * outSize) + cpuLoss;
                return totalSampleLoss / (batchSize * outSize);
            }

            EnsureHostWeightsUpToDate();

            double totalLoss = 0.0;
            object cpuSyncLock = new object();
            long cpuStepSeedBase = (_optimizerStep + 1) * 1000003L + _baseSeed;
            bool useParallelBatch = _device != ExecutionDevice.None && batchSize > 1;

            if (useParallelBatch)
            {
                Parallel.For(
                    0,
                    batchSize,
                    () => 0.0,
                    (b, state, localLoss) =>
                    {
                        Random sampleRng = new Random(unchecked((int)(cpuStepSeedBase + b)));
                        localLoss += ComputeSampleGradients(batchInputs[b], batchTargets[b], outSize, cpuSyncLock, sampleRng);
                        return localLoss;
                    },
                    localLoss =>
                    {
                        lock (cpuSyncLock)
                        {
                            totalLoss += localLoss;
                        }
                    });
            }
            else
            {
                for (int b = 0; b < batchSize; b++)
                {
                    Random sampleRng = new Random(unchecked((int)(cpuStepSeedBase + b)));
                    totalLoss += ComputeSampleGradients(batchInputs[b], batchTargets[b], outSize, cpuSyncLock, sampleRng);
                }
            }

            _optimizerStep++;
            for (int l = 0; l < _layers.Length; l++)
            {
                _layers[l].ApplyGradients(
                    learningRate: learningRate,
                    batchSize: batchSize,
                    optimizer: optimizer,
                    timeStep: _optimizerStep,
                    beta1: beta1,
                    beta2: beta2,
                    epsilon: epsilon,
                    weightDecay: weightDecay);
            }

            return totalLoss / (batchSize * outSize);
        }

        private double ComputeSampleGradients(double[] input, double[] target, int outSize, object syncLock, Random sampleRng)
        {
            if (input.Length != InputSize)
                throw new ArgumentException($"Expected input size {InputSize}, got {input.Length}.");
            if (target.Length != outSize)
                throw new ArgumentException($"Expected target size {outSize}, got {target.Length}.");

            double[][] layerInputs = new double[_layers.Length][];
            double[][] layerPreActivations = new double[_layers.Length][];
            double[][] layerOutputs = new double[_layers.Length][];

            double[] current = input;
            for (int l = 0; l < _layers.Length; l++)
            {
                layerInputs[l] = current;
                layerPreActivations[l] = new double[_layers[l].OutputSize];
                layerOutputs[l] = new double[_layers[l].OutputSize];
                _layers[l].ForwardWithCache(current, layerPreActivations[l], layerOutputs[l], isTraining: true, random: sampleRng);
                current = layerOutputs[l];
            }

            double sampleLoss = 0.0;
            double[] gradOutput = new double[outSize];
            for (int o = 0; o < outSize; o++)
            {
                double diff = current[o] - target[o];
                sampleLoss += 0.5 * diff * diff;
                gradOutput[o] = diff;
            }

            double[] grad = gradOutput;
            for (int l = _layers.Length - 1; l >= 0; l--)
            {
                grad = _layers[l].BackwardAndAccumulate(
                    layerInputs[l],
                    layerPreActivations[l],
                    grad,
                    syncLock);
            }

            return sampleLoss;
        }

        public void Fit(
            double[][] inputs,
            double[][] targets,
            int epochs,
            double learningRate = 0.002,
            int batchSize = 32,
            Action<int, double> onEpochEnd = null,
            Action<int, int, int, int, double> onBatchEnd = null,
            bool shuffleEachEpoch = true,
            int seed = 42,
            double? minLearningRate = null,
            OptimizerType optimizer = OptimizerType.Adam,
            double beta1 = 0.9,
            double beta2 = 0.999,
            double epsilon = 1e-8,
            double weightDecay = 0.0)
        {
            if (inputs == null)
                throw new ArgumentNullException(nameof(inputs));
            if (targets == null)
                throw new ArgumentNullException(nameof(targets));
            if (inputs.Length == 0 || inputs.Length != targets.Length)
                throw new ArgumentException("Inputs and targets must be non-empty and match in length.");
            if (epochs <= 0)
                throw new ArgumentOutOfRangeException(nameof(epochs));
            if (learningRate <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(learningRate));
            if (batchSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(batchSize));
            if (minLearningRate.HasValue && (minLearningRate.Value < 0.0 || minLearningRate.Value > learningRate))
                throw new ArgumentOutOfRangeException(nameof(minLearningRate), "minLearningRate must be between 0 and learningRate.");

            int sampleCount = inputs.Length;
            int totalBatches = (sampleCount + batchSize - 1) / batchSize;

            int[] indices = new int[sampleCount];
            for (int i = 0; i < sampleCount; i++)
                indices[i] = i;

            Random rng = new Random(seed);

            double[][] fullBatchX = new double[batchSize][];
            double[][] fullBatchY = new double[batchSize][];

            for (int epoch = 1; epoch <= epochs; epoch++)
            {
                double currentLr = ComputeEpochLearningRate(learningRate, minLearningRate, epoch, epochs);

                if (shuffleEachEpoch && sampleCount > 1)
                {
                    for (int i = sampleCount - 1; i > 0; i--)
                    {
                        int j = rng.Next(i + 1);
                        int tmp = indices[i];
                        indices[i] = indices[j];
                        indices[j] = tmp;
                    }
                }

                double epochLoss = 0.0;
                int batchIndex = 0;

                for (int start = 0; start < sampleCount; start += batchSize)
                {
                    batchIndex++;
                    int count = Math.Min(batchSize, sampleCount - start);

                    double[][] batchX = count == batchSize ? fullBatchX : new double[count][];
                    double[][] batchY = count == batchSize ? fullBatchY : new double[count][];

                    for (int b = 0; b < count; b++)
                    {
                        int idx = indices[start + b];
                        batchX[b] = inputs[idx];
                        batchY[b] = targets[idx];
                    }

                    double batchLoss = TrainStep(batchX, batchY, currentLr, optimizer, beta1, beta2, epsilon, weightDecay);
                    epochLoss += batchLoss * count;

                    onBatchEnd?.Invoke(epoch, epochs, batchIndex, totalBatches, batchLoss);
                }

                epochLoss /= sampleCount;

                EnsureHostWeightsUpToDate();
                onEpochEnd?.Invoke(epoch, epochLoss);
            }
        }

        public void ResetOptimizer()
        {
            _optimizerStep = 0;
            _gpuEngine?.ResetOptimizerState();
            for (int i = 0; i < _layers.Length; i++)
            {
                _layers[i].ResetOptimizerState();
            }
        }

        private static double ComputeEpochLearningRate(double initialLr, double? minLr, int epoch, int totalEpochs)
        {
            if (!minLr.HasValue || totalEpochs <= 1)
                return initialLr;

            double progress = (double)(epoch - 1) / (totalEpochs - 1);
            double cosineFactor = 0.5 * (1.0 + Math.Cos(Math.PI * progress));
            return minLr.Value + (initialLr - minLr.Value) * cosineFactor;
        }

        public void Save(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path cannot be empty.", nameof(filePath));

            EnsureHostWeightsUpToDate();

            string directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (FileStream fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (BinaryWriter writer = new BinaryWriter(fs))
            {
                writer.Write("NNET");
                writer.Write(3);
                writer.Write(InputSize);
                writer.Write((int)_device);
                writer.Write(_gpuWorkloadRatio);
                writer.Write(_baseSeed);
                writer.Write(_layers.Length);

                for (int i = 0; i < _layers.Length; i++)
                {
                    _layers[i].WriteTo(writer);
                }
            }
        }

        public static NeuralNet Load(string filePath, ExecutionDevice? overrideDevice = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path cannot be empty.", nameof(filePath));
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"Model file not found: {filePath}", filePath);

            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (BinaryReader reader = new BinaryReader(fs))
            {
                string magic = reader.ReadString();
                if (magic != "NNET")
                    throw new InvalidDataException("Invalid neural network file format.");

                int version = reader.ReadInt32();
                if (version < 1 || version > 3)
                    throw new InvalidDataException($"Unsupported model file version: {version}.");

                int inputSize = reader.ReadInt32();
                ExecutionDevice device;
                double gpuRatio = 0.7;

                if (version >= 3)
                {
                    device = (ExecutionDevice)reader.ReadInt32();
                    gpuRatio = reader.ReadDouble();
                }
                else
                {
                    bool useParallel = reader.ReadBoolean();
                    device = useParallel ? ExecutionDevice.CPU : ExecutionDevice.None;
                }

                if (overrideDevice.HasValue)
                    device = overrideDevice.Value;

                int baseSeed = version >= 2 ? reader.ReadInt32() : 42;
                int layerCount = reader.ReadInt32();

                ILayer[] layers = new ILayer[layerCount];
                for (int i = 0; i < layerCount; i++)
                {
                    layers[i] = version >= 2
                        ? LayerSerializer.ReadFrom(reader)
                        : DenseLayer.ReadPayload(reader);
                }

                return new NeuralNet(inputSize, layers, device, baseSeed, gpuRatio);
            }
        }

        public void Dispose()
        {
            _gpuEngine?.Dispose();
        }
    }
}
