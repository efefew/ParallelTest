namespace NeuralNetwork
{
    public sealed class NeuralNet
    {
        private readonly ILayer[] _layers;
        private readonly bool _useParallel;
        private readonly int _baseSeed;
        private long _optimizerStep;

        public int InputSize { get; }
        public int OutputSize => _layers[_layers.Length - 1].OutputSize;
        public int LayerCount => _layers.Length;

        internal NeuralNet(int inputSize, ILayer[] layers, bool useParallel = true, int seed = 42)
        {
            if (inputSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(inputSize));
            if (layers == null || layers.Length == 0)
                throw new ArgumentException("Network must contain at least one layer.", nameof(layers));

            InputSize = inputSize;
            _layers = layers;
            _useParallel = useParallel;
            _baseSeed = seed;
        }

        public double[] Predict(double[] input)
        {
            if (input == null)
                throw new ArgumentNullException(nameof(input));
            if (input.Length != InputSize)
                throw new ArgumentException($"Expected input size {InputSize}, got {input.Length}.", nameof(input));

            double[] current = input;
            for (int i = 0; i < _layers.Length; i++)
            {
                current = _layers[i].Forward(current, _useParallel, isTraining: false);
            }
            return current;
        }

        public double[][] PredictBatch(double[][] inputs, Action<int, int> onProgress = null)
        {
            if (inputs == null)
                throw new ArgumentNullException(nameof(inputs));

            int total = inputs.Length;
            double[][] outputs = new double[total][];

            if (_useParallel && total > 1)
            {
                int completed = 0;
                Parallel.For(0, total, i =>
                {
                    outputs[i] = Predict(inputs[i]);

                    if (onProgress != null)
                    {
                        int current = Interlocked.Increment(ref completed);
                        if ((current & 0x3FF) == 0 || current == total)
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
                    if (onProgress != null && (((i + 1) & 0x3FF) == 0 || i + 1 == total))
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
            double totalLoss = 0.0;
            object syncLock = new object();
            long stepSeedBase = (_optimizerStep + 1) * 1000003L + _baseSeed;

            if (_useParallel && batchSize > 1)
            {
                Parallel.For(
                    0,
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
                            totalLoss += localLoss;
                        }
                    });
            }
            else
            {
                for (int b = 0; b < batchSize; b++)
                {
                    Random sampleRng = new Random(unchecked((int)(stepSeedBase + b)));
                    totalLoss += ComputeSampleGradients(batchInputs[b], batchTargets[b], outSize, syncLock, sampleRng);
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
                onEpochEnd?.Invoke(epoch, epochLoss);
            }
        }

        public void ResetOptimizer()
        {
            _optimizerStep = 0;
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

            string directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (FileStream fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (BinaryWriter writer = new BinaryWriter(fs))
            {
                writer.Write("NNET");
                writer.Write(2);
                writer.Write(InputSize);
                writer.Write(_useParallel);
                writer.Write(_baseSeed);
                writer.Write(_layers.Length);

                for (int i = 0; i < _layers.Length; i++)
                {
                    _layers[i].WriteTo(writer);
                }
            }
        }

        public static NeuralNet Load(string filePath)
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
                if (version != 1 && version != 2)
                    throw new InvalidDataException($"Unsupported model file version: {version}.");

                int inputSize = reader.ReadInt32();
                bool useParallel = reader.ReadBoolean();
                int baseSeed = version >= 2 ? reader.ReadInt32() : 42;
                int layerCount = reader.ReadInt32();

                ILayer[] layers = new ILayer[layerCount];
                for (int i = 0; i < layerCount; i++)
                {
                    layers[i] = version >= 2
                        ? LayerSerializer.ReadFrom(reader)
                        : DenseLayer.ReadPayload(reader);
                }

                return new NeuralNet(inputSize, layers, useParallel, baseSeed);
            }
        }
    }
}
