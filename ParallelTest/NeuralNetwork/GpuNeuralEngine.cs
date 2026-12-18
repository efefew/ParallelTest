using ILGPU;
using ILGPU.Runtime;

namespace NeuralNetwork
{
    /// <summary>
    /// GPU-ускоритель прямого прохода (Forward), обратного распространения ошибки (Backward)
    /// и оптимизаторов (SGD, SGDMomentum, Nesterov, RMSprop, Adam, AdamW) на базе ILGPU (double precision).
    /// </summary>
    internal sealed class GpuNeuralEngine : IDisposable
    {
        private readonly Context CONTEXT;
        private readonly Accelerator ACCELERATOR;
        private readonly object GPU_LOCK = new();
        private bool _disposed;

        // Ядро прямого прохода с сохранением preActivations (Z) и outputs (A)
        private readonly Action<Index2D, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, int, int, int> FORWARD_CACHE_KERNEL;

        // Ядро ошибки на выходном слое (MSE)
        private readonly Action<Index2D, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, int> OUTPUT_ERROR_KERNEL;

        // Ядро умножения градиента на производную активации: delta = gradOut * f'(Z)
        private readonly Action<Index2D, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, int, int> APPLY_DERIVATIVE_KERNEL;

        // Ядро градиентов по весам: dW[i, j] = sum_b(delta[b, i] * input[b, j])
        private readonly Action<Index2D, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, int, int, int> WEIGHT_GRAD_KERNEL;

        // Ядро градиентов по смещениям: dB[i] = sum_b(delta[b, i])
        private readonly Action<Index1D, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, int, int> BIAS_GRAD_KERNEL;

        // Ядро распространения градиента на предыдущий слой: dX[b, j] = sum_i(W[i, j] * delta[b, i])
        private readonly Action<Index2D, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, int, int> INPUT_GRAD_KERNEL;

        // Ядра обновления параметров на GPU (поддержка всех 6 оптимизаторов)
        private readonly Action<Index1D, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, double, double, int, double, double, double, double, double, double> UPDATE_WEIGHTS_KERNEL;
        private readonly Action<Index1D, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, ArrayView1D<double, Stride1D.Dense>, double, double, int, double, double, double, double> UPDATE_BIASES_KERNEL;

        // Постоянные буферы состояний оптимизатора на GPU для каждого слоя
        private MemoryBuffer1D<double, Stride1D.Dense>[] _gpuWeights;
        private MemoryBuffer1D<double, Stride1D.Dense>[] _gpuBiases;
        private MemoryBuffer1D<double, Stride1D.Dense>[] _gpuMWeights;
        private MemoryBuffer1D<double, Stride1D.Dense>[] _gpuVWeights;
        private MemoryBuffer1D<double, Stride1D.Dense>[] _gpuMBiases;
        private MemoryBuffer1D<double, Stride1D.Dense>[] _gpuVBiases;
        private DenseLayer[] _cachedLayers;
        private long _gpuStep;

        public string AcceleratorName => ACCELERATOR.Name;
        public AcceleratorType AcceleratorKind => ACCELERATOR.AcceleratorType;

        public GpuNeuralEngine()
        {
            CONTEXT = Context.Create(builder => builder.Default().EnableAlgorithms());
            Device preferredDevice = CONTEXT.GetPreferredDevice(preferCPU: false);
            ACCELERATOR = preferredDevice.CreateAccelerator(CONTEXT);

            FORWARD_CACHE_KERNEL = ACCELERATOR.LoadAutoGroupedStreamKernel<
                Index2D,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                int, int, int>(ForwardWithCacheKernel);

            OUTPUT_ERROR_KERNEL = ACCELERATOR.LoadAutoGroupedStreamKernel<
                Index2D,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                int>(OutputErrorKernel);

            APPLY_DERIVATIVE_KERNEL = ACCELERATOR.LoadAutoGroupedStreamKernel<
                Index2D,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                int, int>(ApplyDerivativeKernel);

            WEIGHT_GRAD_KERNEL = ACCELERATOR.LoadAutoGroupedStreamKernel<
                Index2D,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                int, int, int>(WeightGradKernel);

            BIAS_GRAD_KERNEL = ACCELERATOR.LoadAutoGroupedStreamKernel<
                Index1D,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                int, int>(BiasGradKernel);

            INPUT_GRAD_KERNEL = ACCELERATOR.LoadAutoGroupedStreamKernel<
                Index2D,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                int, int>(InputGradKernel);

            UPDATE_WEIGHTS_KERNEL = ACCELERATOR.LoadAutoGroupedStreamKernel<
                Index1D,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                double, double, int, double, double, double, double, double, double>(UpdateWeightsKernel);

            UPDATE_BIASES_KERNEL = ACCELERATOR.LoadAutoGroupedStreamKernel<
                Index1D,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                ArrayView1D<double, Stride1D.Dense>,
                double, double, int, double, double, double, double>(UpdateBiasesKernel);
        }

        private static void ForwardWithCacheKernel(
            Index2D index,
            ArrayView1D<double, Stride1D.Dense> inputs,
            ArrayView1D<double, Stride1D.Dense> weights,
            ArrayView1D<double, Stride1D.Dense> biases,
            ArrayView1D<double, Stride1D.Dense> preActivations,
            ArrayView1D<double, Stride1D.Dense> outputs,
            int inputSize,
            int outputSize,
            int activationCode)
        {
            int sampleIdx = index.X;
            int neuronIdx = index.Y;

            int inOffset = sampleIdx * inputSize;
            int wOffset = neuronIdx * inputSize;

            double sum = biases[neuronIdx];
            for (int j = 0; j < inputSize; j++)
            {
                sum += weights[wOffset + j] * inputs[inOffset + j];
            }

            int outIdx = sampleIdx * outputSize + neuronIdx;
            preActivations[outIdx] = sum;
            outputs[outIdx] = ActivateGpu(sum, activationCode);
        }

        private static void OutputErrorKernel(
            Index2D index,
            ArrayView1D<double, Stride1D.Dense> predictions,
            ArrayView1D<double, Stride1D.Dense> targets,
            ArrayView1D<double, Stride1D.Dense> gradOutput,
            ArrayView1D<double, Stride1D.Dense> sampleLosses,
            int outputSize)
        {
            int idx = index.X * outputSize + index.Y;
            double diff = predictions[idx] - targets[idx];
            gradOutput[idx] = diff;
            sampleLosses[idx] = 0.5 * diff * diff;
        }

        private static void ApplyDerivativeKernel(
            Index2D index,
            ArrayView1D<double, Stride1D.Dense> gradOut,
            ArrayView1D<double, Stride1D.Dense> preAct,
            ArrayView1D<double, Stride1D.Dense> delta,
            int outputSize,
            int activationCode)
        {
            int idx = index.X * outputSize + index.Y;
            delta[idx] = gradOut[idx] * DerivativeGpu(preAct[idx], activationCode);
        }

        private static void WeightGradKernel(
            Index2D index,
            ArrayView1D<double, Stride1D.Dense> delta,
            ArrayView1D<double, Stride1D.Dense> layerInput,
            ArrayView1D<double, Stride1D.Dense> weightGrads,
            int batchSize,
            int inputSize,
            int outputSize)
        {
            int neuronIdx = index.X;
            int inIdx = index.Y;

            double acc = 0.0;
            for (int b = 0; b < batchSize; b++)
            {
                acc += delta[b * outputSize + neuronIdx] * layerInput[b * inputSize + inIdx];
            }
            weightGrads[neuronIdx * inputSize + inIdx] = acc;
        }

        private static void BiasGradKernel(
            Index1D neuronIdx,
            ArrayView1D<double, Stride1D.Dense> delta,
            ArrayView1D<double, Stride1D.Dense> biasGrads,
            int batchSize,
            int outputSize)
        {
            double acc = 0.0;
            for (int b = 0; b < batchSize; b++)
            {
                acc += delta[b * outputSize + neuronIdx];
            }
            biasGrads[neuronIdx] = acc;
        }

        private static void InputGradKernel(
            Index2D index,
            ArrayView1D<double, Stride1D.Dense> weights,
            ArrayView1D<double, Stride1D.Dense> delta,
            ArrayView1D<double, Stride1D.Dense> gradPrev,
            int inputSize,
            int outputSize)
        {
            int sampleIdx = index.X;
            int inIdx = index.Y;

            double acc = 0.0;
            int dOffset = sampleIdx * outputSize;
            for (int i = 0; i < outputSize; i++)
            {
                acc += weights[i * inputSize + inIdx] * delta[dOffset + i];
            }
            gradPrev[sampleIdx * inputSize + inIdx] = acc;
        }

        private static void UpdateWeightsKernel(
            Index1D idx,
            ArrayView1D<double, Stride1D.Dense> weights,
            ArrayView1D<double, Stride1D.Dense> grads,
            ArrayView1D<double, Stride1D.Dense> m,
            ArrayView1D<double, Stride1D.Dense> v,
            double lr,
            double invBatch,
            int optimizerCode,
            double beta1,
            double beta2,
            double epsilon,
            double weightDecay,
            double adamStepSize,
            double adamwDecayFactor)
        {
            double g = grads[idx] * invBatch;
            double w = weights[idx];

            switch (optimizerCode)
            {
                case 0: // SGD
                    if (weightDecay > 0.0) g += weightDecay * w;
                    weights[idx] = w - lr * g;
                    break;

                case 1: // SGDMomentum
                    if (weightDecay > 0.0) g += weightDecay * w;
                    double vm = beta1 * v[idx] + g;
                    v[idx] = vm;
                    weights[idx] = w - lr * vm;
                    break;

                case 2: // Nesterov
                    if (weightDecay > 0.0) g += weightDecay * w;
                    double vn = beta1 * v[idx] + g;
                    v[idx] = vn;
                    weights[idx] = w - lr * (g + beta1 * vn);
                    break;

                case 3: // RMSprop
                    if (weightDecay > 0.0) g += weightDecay * w;
                    double sr = beta2 * v[idx] + (1.0 - beta2) * (g * g);
                    v[idx] = sr;
                    weights[idx] = w - lr * g / (Math.Sqrt(sr) + epsilon);
                    break;

                case 4: // Adam
                    if (weightDecay > 0.0) g += weightDecay * w;
                    double ma = beta1 * m[idx] + (1.0 - beta1) * g;
                    double va = beta2 * v[idx] + (1.0 - beta2) * (g * g);
                    m[idx] = ma;
                    v[idx] = va;
                    weights[idx] = w - adamStepSize * ma / (Math.Sqrt(va) + epsilon);
                    break;

                case 5: // AdamW
                    if (weightDecay > 0.0) w *= adamwDecayFactor;
                    double maw = beta1 * m[idx] + (1.0 - beta1) * g;
                    double vaw = beta2 * v[idx] + (1.0 - beta2) * (g * g);
                    m[idx] = maw;
                    v[idx] = vaw;
                    weights[idx] = w - adamStepSize * maw / (Math.Sqrt(vaw) + epsilon);
                    break;
            }
        }

        private static void UpdateBiasesKernel(
            Index1D idx,
            ArrayView1D<double, Stride1D.Dense> biases,
            ArrayView1D<double, Stride1D.Dense> grads,
            ArrayView1D<double, Stride1D.Dense> m,
            ArrayView1D<double, Stride1D.Dense> v,
            double lr,
            double invBatch,
            int optimizerCode,
            double beta1,
            double beta2,
            double epsilon,
            double adamStepSize)
        {
            double g = grads[idx] * invBatch;
            double b = biases[idx];

            switch (optimizerCode)
            {
                case 0: // SGD
                    biases[idx] = b - lr * g;
                    break;

                case 1: // SGDMomentum
                    double vm = beta1 * v[idx] + g;
                    v[idx] = vm;
                    biases[idx] = b - lr * vm;
                    break;

                case 2: // Nesterov
                    double vn = beta1 * v[idx] + g;
                    v[idx] = vn;
                    biases[idx] = b - lr * (g + beta1 * vn);
                    break;

                case 3: // RMSprop
                    double sr = beta2 * v[idx] + (1.0 - beta2) * (g * g);
                    v[idx] = sr;
                    biases[idx] = b - lr * g / (Math.Sqrt(sr) + epsilon);
                    break;

                case 4: // Adam
                case 5: // AdamW
                    double ma = beta1 * m[idx] + (1.0 - beta1) * g;
                    double va = beta2 * v[idx] + (1.0 - beta2) * (g * g);
                    m[idx] = ma;
                    v[idx] = va;
                    biases[idx] = b - adamStepSize * ma / (Math.Sqrt(va) + epsilon);
                    break;
            }
        }

        private static double ActivateGpu(double x, int activationCode)
        {
            switch (activationCode)
            {
                case 0: // Linear
                    return x;
                case 1: // ReLU
                    return x > 0.0 ? x : 0.0;
                case 2: // Sigmoid
                    if (x >= 0.0)
                        return 1.0 / (1.0 + Math.Exp(-x));
                    double zs = Math.Exp(x);
                    return zs / (1.0 + zs);
                case 3: // Tanh
                    return Math.Tanh(x);
                case 4: // Swish
                    if (x >= 0.0)
                        return x / (1.0 + Math.Exp(-x));
                    double ez = Math.Exp(x);
                    return x * (ez / (1.0 + ez));
                case 5: // Mish
                    double sp = x > 20.0 ? x : (x < -20.0 ? Math.Exp(x) : Math.Log(1.0 + Math.Exp(x)));
                    return x * Math.Tanh(sp);
                default:
                    return x;
            }
        }

        private static double DerivativeGpu(double x, int activationCode)
        {
            switch (activationCode)
            {
                case 0: // Linear
                    return 1.0;
                case 1: // ReLU
                    return x > 0.0 ? 1.0 : 0.0;
                case 2: // Sigmoid
                    double s = x >= 0.0 ? 1.0 / (1.0 + Math.Exp(-x)) : Math.Exp(x) / (1.0 + Math.Exp(x));
                    return s * (1.0 - s);
                case 3: // Tanh
                    double t = Math.Tanh(x);
                    return 1.0 - t * t;
                case 4: // Swish
                    double sig = x >= 0.0 ? 1.0 / (1.0 + Math.Exp(-x)) : Math.Exp(x) / (1.0 + Math.Exp(x));
                    double sw = x * sig;
                    return sw + sig * (1.0 - sw);
                case 5: // Mish
                    if (x > 20.0) return 1.0;
                    if (x < -20.0) return 0.0;
                    double ex = Math.Exp(x);
                    double sp = Math.Log(1.0 + ex);
                    double tsp = Math.Tanh(sp);
                    double sigm = ex / (1.0 + ex);
                    double sech2 = 1.0 - tsp * tsp;
                    return tsp + x * sech2 * sigm;
                default:
                    return 1.0;
            }
        }

        private void EnsureDeviceModelBuffers(DenseLayer[] layers)
        {
            if (_gpuWeights != null && ReferenceEquals(_cachedLayers, layers))
                return;

            ReleaseDeviceModelBuffers();
            _cachedLayers = layers;
            int count = layers.Length;

            _gpuWeights = new MemoryBuffer1D<double, Stride1D.Dense>[count];
            _gpuBiases = new MemoryBuffer1D<double, Stride1D.Dense>[count];
            _gpuMWeights = new MemoryBuffer1D<double, Stride1D.Dense>[count];
            _gpuVWeights = new MemoryBuffer1D<double, Stride1D.Dense>[count];
            _gpuMBiases = new MemoryBuffer1D<double, Stride1D.Dense>[count];
            _gpuVBiases = new MemoryBuffer1D<double, Stride1D.Dense>[count];

            for (int l = 0; l < count; l++)
            {
                DenseLayer layer = layers[l];
                int wLen = layer.OutputSize * layer.InputSize;
                int bLen = layer.OutputSize;

                double[] flatW = new double[wLen];
                Buffer.BlockCopy(layer.Weights, 0, flatW, 0, wLen * sizeof(double));

                _gpuWeights[l] = ACCELERATOR.Allocate1D(flatW);
                _gpuBiases[l] = ACCELERATOR.Allocate1D(layer.Biases);

                _gpuMWeights[l] = ACCELERATOR.Allocate1D<double>(wLen);
                _gpuVWeights[l] = ACCELERATOR.Allocate1D<double>(wLen);
                _gpuMBiases[l] = ACCELERATOR.Allocate1D<double>(bLen);
                _gpuVBiases[l] = ACCELERATOR.Allocate1D<double>(bLen);

                _gpuMWeights[l].MemSetToZero();
                _gpuVWeights[l].MemSetToZero();
                _gpuMBiases[l].MemSetToZero();
                _gpuVBiases[l].MemSetToZero();
            }
        }

        /// <summary>
        /// Копирует актуальные веса с GPU обратно в объекты DenseLayer на CPU.
        /// </summary>
        public void SyncWeightsToHost(DenseLayer[] layers)
        {
            lock (GPU_LOCK)
            {
                if (_gpuWeights == null)
                    return;

                ACCELERATOR.Synchronize();
                for (int l = 0; l < layers.Length; l++)
                {
                    DenseLayer layer = layers[l];
                    double[] flatW = _gpuWeights[l].GetAsArray1D();
                    double[] b = _gpuBiases[l].GetAsArray1D();

                    Buffer.BlockCopy(flatW, 0, layer.Weights, 0, flatW.Length * sizeof(double));
                    Array.Copy(b, layer.Biases, b.Length);
                }
            }
        }

        public void ResetOptimizerState()
        {
            lock (GPU_LOCK)
            {
                _gpuStep = 0;
                if (_gpuMWeights == null) return;
                for (int l = 0; l < _gpuMWeights.Length; l++)
                {
                    _gpuMWeights[l].MemSetToZero();
                    _gpuVWeights[l].MemSetToZero();
                    _gpuMBiases[l].MemSetToZero();
                    _gpuVBiases[l].MemSetToZero();
                }
            }
        }

        /// <summary>
        /// Выполняет полный шаг обучения батча (Forward -> Backward -> Update Optimizer) целиком на GPU.
        /// </summary>
        public double TrainBatchOnGpu(
            double[][] batchInputs,
            double[][] batchTargets,
            DenseLayer[] layers,
            double learningRate,
            OptimizerType optimizer,
            double beta1,
            double beta2,
            double epsilon,
            double weightDecay)
        {
            int batchSize = batchInputs.Length;
            int layerCount = layers.Length;
            int inSize0 = layers[0].InputSize;
            int outSizeLast = layers[layerCount - 1].OutputSize;

            double[] flatInputs = new double[batchSize * inSize0];
            double[] flatTargets = new double[batchSize * outSizeLast];

            for (int b = 0; b < batchSize; b++)
            {
                Array.Copy(batchInputs[b], 0, flatInputs, b * inSize0, inSize0);
                Array.Copy(batchTargets[b], 0, flatTargets, b * outSizeLast, outSizeLast);
            }

            lock (GPU_LOCK)
            {
                EnsureDeviceModelBuffers(layers);
                _gpuStep++;

                MemoryBuffer1D<double, Stride1D.Dense> dInput = ACCELERATOR.Allocate1D(flatInputs);
                MemoryBuffer1D<double, Stride1D.Dense> dTargets = ACCELERATOR.Allocate1D(flatTargets);

                MemoryBuffer1D<double, Stride1D.Dense>[] dPreActs = new MemoryBuffer1D<double, Stride1D.Dense>[layerCount];
                MemoryBuffer1D<double, Stride1D.Dense>[] dActs = new MemoryBuffer1D<double, Stride1D.Dense>[layerCount];

                try
                {
                    MemoryBuffer1D<double, Stride1D.Dense> currentIn = dInput;
                    for (int l = 0; l < layerCount; l++)
                    {
                        int inSz = layers[l].InputSize;
                        int outSz = layers[l].OutputSize;

                        dPreActs[l] = ACCELERATOR.Allocate1D<double>(batchSize * outSz);
                        dActs[l] = ACCELERATOR.Allocate1D<double>(batchSize * outSz);

                        FORWARD_CACHE_KERNEL(
                            new Index2D(batchSize, outSz),
                            currentIn.View,
                            _gpuWeights[l].View,
                            _gpuBiases[l].View,
                            dPreActs[l].View,
                            dActs[l].View,
                            inSz,
                            outSz,
                            (int)layers[l].Activation);

                        currentIn = dActs[l];
                    }

                    int totalOutElems = batchSize * outSizeLast;
                    double totalLoss = 0.0;
                    MemoryBuffer1D<double, Stride1D.Dense> dGradUpstream;

                    using (MemoryBuffer1D<double, Stride1D.Dense> dLosses = ACCELERATOR.Allocate1D<double>(totalOutElems))
                    {
                        dGradUpstream = ACCELERATOR.Allocate1D<double>(totalOutElems);
                        OUTPUT_ERROR_KERNEL(
                            new Index2D(batchSize, outSizeLast),
                            dActs[layerCount - 1].View,
                            dTargets.View,
                            dGradUpstream.View,
                            dLosses.View,
                            outSizeLast);

                        double[] hostLosses = dLosses.GetAsArray1D();
                        for (int i = 0; i < hostLosses.Length; i++)
                            totalLoss += hostLosses[i];
                    }

                    double invBatch = 1.0 / batchSize;
                    double bc1 = 1.0 - Math.Pow(beta1, _gpuStep);
                    double bc2 = 1.0 - Math.Pow(beta2, _gpuStep);
                    double adamStepSize = learningRate * Math.Sqrt(bc2) / bc1;
                    double adamwDecayFactor = 1.0 - learningRate * weightDecay;

                    for (int l = layerCount - 1; l >= 0; l--)
                    {
                        int inSz = layers[l].InputSize;
                        int outSz = layers[l].OutputSize;
                        ArrayView1D<double, Stride1D.Dense> layerInputView = (l == 0) ? dInput.View : dActs[l - 1].View;

                        using (MemoryBuffer1D<double, Stride1D.Dense> dDelta = ACCELERATOR.Allocate1D<double>(batchSize * outSz))
                        using (MemoryBuffer1D<double, Stride1D.Dense> dWeightGrads = ACCELERATOR.Allocate1D<double>(outSz * inSz))
                        using (MemoryBuffer1D<double, Stride1D.Dense> dBiasGrads = ACCELERATOR.Allocate1D<double>(outSz))
                        {
                            APPLY_DERIVATIVE_KERNEL(
                                new Index2D(batchSize, outSz),
                                dGradUpstream.View,
                                dPreActs[l].View,
                                dDelta.View,
                                outSz,
                                (int)layers[l].Activation);

                            WEIGHT_GRAD_KERNEL(
                                new Index2D(outSz, inSz),
                                dDelta.View,
                                layerInputView,
                                dWeightGrads.View,
                                batchSize,
                                inSz,
                                outSz);

                            BIAS_GRAD_KERNEL(
                                outSz,
                                dDelta.View,
                                dBiasGrads.View,
                                batchSize,
                                outSz);

                            MemoryBuffer1D<double, Stride1D.Dense> dNextUpstream = null;
                            if (l > 0)
                            {
                                dNextUpstream = ACCELERATOR.Allocate1D<double>(batchSize * inSz);
                                INPUT_GRAD_KERNEL(
                                    new Index2D(batchSize, inSz),
                                    _gpuWeights[l].View,
                                    dDelta.View,
                                    dNextUpstream.View,
                                    inSz,
                                    outSz);
                            }

                            UPDATE_WEIGHTS_KERNEL(
                                outSz * inSz,
                                _gpuWeights[l].View,
                                dWeightGrads.View,
                                _gpuMWeights[l].View,
                                _gpuVWeights[l].View,
                                learningRate,
                                invBatch,
                                (int)optimizer,
                                beta1,
                                beta2,
                                epsilon,
                                weightDecay,
                                adamStepSize,
                                adamwDecayFactor);

                            UPDATE_BIASES_KERNEL(
                                outSz,
                                _gpuBiases[l].View,
                                dBiasGrads.View,
                                _gpuMBiases[l].View,
                                _gpuVBiases[l].View,
                                learningRate,
                                invBatch,
                                (int)optimizer,
                                beta1,
                                beta2,
                                epsilon,
                                adamStepSize);

                            dGradUpstream.Dispose();
                            dGradUpstream = dNextUpstream;
                        }
                    }

                    dGradUpstream?.Dispose();
                    return totalLoss / totalOutElems;
                }
                finally
                {
                    for (int l = 0; l < layerCount; l++)
                    {
                        dPreActs[l]?.Dispose();
                        dActs[l]?.Dispose();
                    }
                    dTargets.Dispose();
                    dInput.Dispose();
                }
            }
        }

        /// <summary>
        /// Выполняет пакетный прямой проход на GPU.
        /// </summary>
        public double[][] ForwardDenseChain(double[][] batchInputs, DenseLayer[] layers, Action<int, int> onProgress = null)
        {
            int sampleCount = batchInputs.Length;
            int firstInputSize = layers[0].InputSize;

            double[] flatCurrent = new double[sampleCount * firstInputSize];
            for (int s = 0; s < sampleCount; s++)
            {
                Array.Copy(batchInputs[s], 0, flatCurrent, s * firstInputSize, firstInputSize);
            }

            lock (GPU_LOCK)
            {
                EnsureDeviceModelBuffers(layers);

                for (int l = 0; l < layers.Length; l++)
                {
                    int inSize = layers[l].InputSize;
                    int outSize = layers[l].OutputSize;

                    using (MemoryBuffer1D<double, Stride1D.Dense> dIn = ACCELERATOR.Allocate1D(flatCurrent))
                    using (MemoryBuffer1D<double, Stride1D.Dense> dPre = ACCELERATOR.Allocate1D<double>(sampleCount * outSize))
                    using (MemoryBuffer1D<double, Stride1D.Dense> dOut = ACCELERATOR.Allocate1D<double>(sampleCount * outSize))
                    {
                        FORWARD_CACHE_KERNEL(
                            new Index2D(sampleCount, outSize),
                            dIn.View,
                            _gpuWeights[l].View,
                            _gpuBiases[l].View,
                            dPre.View,
                            dOut.View,
                            inSize,
                            outSize,
                            (int)layers[l].Activation);

                        ACCELERATOR.Synchronize();
                        flatCurrent = dOut.GetAsArray1D();
                    }

                    onProgress?.Invoke((int)((long)(l + 1) * sampleCount / layers.Length), sampleCount);
                }
            }

            int finalOutSize = layers[layers.Length - 1].OutputSize;
            double[][] results = new double[sampleCount][];
            for (int s = 0; s < sampleCount; s++)
            {
                double[] row = new double[finalOutSize];
                Array.Copy(flatCurrent, s * finalOutSize, row, 0, finalOutSize);
                results[s] = row;
            }

            return results;
        }

        private void ReleaseDeviceModelBuffers()
        {
            if (_gpuWeights == null) return;
            for (int l = 0; l < _gpuWeights.Length; l++)
            {
                _gpuWeights[l]?.Dispose();
                _gpuBiases[l]?.Dispose();
                _gpuMWeights[l]?.Dispose();
                _gpuVWeights[l]?.Dispose();
                _gpuMBiases[l]?.Dispose();
                _gpuVBiases[l]?.Dispose();
            }
            _gpuWeights = null;
            _cachedLayers = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (GPU_LOCK)
            {
                ReleaseDeviceModelBuffers();
                ACCELERATOR?.Dispose();
                CONTEXT?.Dispose();
            }
        }
    }
}
