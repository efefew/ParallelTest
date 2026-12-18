namespace NeuralNetwork
{
    public class DenseLayer : ILayer
    {
        private const int PARALLEL_THRESHOLD = 64;

        public LayerType Type => LayerType.Dense;
        public int InputSize { get; }
        public int OutputSize { get; }
        public ActivationType Activation { get; }

        public double[,] Weights { get; }
        public double[] Biases { get; }

        private readonly double[,] WEIGHT_GRADIENTS;
        private readonly double[] BIAS_GRADIENTS;

        private readonly double[,] M_WEIGHTS;
        private readonly double[,] V_WEIGHTS;
        private readonly double[] M_BIASES;
        private readonly double[] V_BIASES;

        private readonly object GRAD_LOCK = new();

        public DenseLayer(int inputSize, int outputSize, ActivationType activation, Random random)
            : this(inputSize, outputSize, activation)
        {
            InitializeWeights(random);
        }

        private DenseLayer(int inputSize, int outputSize, ActivationType activation)
        {
            if (inputSize <= 0) throw new ArgumentOutOfRangeException(nameof(inputSize));
            if (outputSize <= 0) throw new ArgumentOutOfRangeException(nameof(outputSize));

            InputSize = inputSize;
            OutputSize = outputSize;
            Activation = activation;

            Weights = new double[outputSize, inputSize];
            Biases = new double[outputSize];

            WEIGHT_GRADIENTS = new double[outputSize, inputSize];
            BIAS_GRADIENTS = new double[outputSize];

            M_WEIGHTS = new double[outputSize, inputSize];
            V_WEIGHTS = new double[outputSize, inputSize];
            M_BIASES = new double[outputSize];
            V_BIASES = new double[outputSize];
        }

        private void InitializeWeights(Random random)
        {
            double stdDev = Activation is ActivationType.ReLu or ActivationType.Swish or ActivationType.Mish
                ? Math.Sqrt(2.0 / InputSize)
                : Math.Sqrt(1.0 / InputSize);

            for (int i = 0; i < OutputSize; i++)
            {
                Biases[i] = 0.0;
                for (int j = 0; j < InputSize; j++)
                {
                    double u1 = 1.0 - random.NextDouble();
                    double u2 = 1.0 - random.NextDouble();
                    double randStdNormal = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
                    Weights[i, j] = randStdNormal * stdDev;
                }
            }
        }

        public double[] Forward(double[] inputs, bool useParallel = true, bool isTraining = false, Random random = null)
        {
            return Forward(inputs, out _, useParallel);
        }

        public double[] Forward(double[] inputs, out double[] preActivations, bool useParallel = true)
        {
            if (inputs == null || inputs.Length != InputSize)
                throw new ArgumentException($"Expected input length {InputSize}.", nameof(inputs));

            double[] preAct = new double[OutputSize];
            double[] outputs = new double[OutputSize];

            if (useParallel && OutputSize >= PARALLEL_THRESHOLD)
            {
                Parallel.For(0, OutputSize, i =>
                {
                    double sum = Biases[i];
                    for (int j = 0; j < InputSize; j++)
                    {
                        sum += Weights[i, j] * inputs[j];
                    }
                    preAct[i] = sum;
                    outputs[i] = Activations.Activate(sum, Activation);
                });
            }
            else
            {
                for (int i = 0; i < OutputSize; i++)
                {
                    double sum = Biases[i];
                    for (int j = 0; j < InputSize; j++)
                    {
                        sum += Weights[i, j] * inputs[j];
                    }
                    preAct[i] = sum;
                    outputs[i] = Activations.Activate(sum, Activation);
                }
            }

            preActivations = preAct;
            return outputs;
        }

        public void ForwardWithCache(
            double[] inputs,
            double[] preActivations,
            double[] outputs,
            bool isTraining = true,
            Random random = null)
        {
            if (inputs == null || inputs.Length != InputSize)
                throw new ArgumentException($"Expected input length {InputSize}.", nameof(inputs));

            for (int i = 0; i < OutputSize; i++)
            {
                double sum = Biases[i];
                for (int j = 0; j < InputSize; j++)
                {
                    sum += Weights[i, j] * inputs[j];
                }
                preActivations[i] = sum;
                outputs[i] = Activations.Activate(sum, Activation);
            }
        }

        public double[] BackwardAndAccumulate(
            double[] lastInputs,
            double[] lastPreActivations,
            double[] outputGradients,
            object? syncLock = null)
        {
            if (outputGradients == null || outputGradients.Length != OutputSize)
                throw new ArgumentException($"Expected gradient length {OutputSize}.", nameof(outputGradients));

            double[] inputGradients = new double[InputSize];
            double[] localBiasGrad = new double[OutputSize];
            double[,] localWeightGrad = new double[OutputSize, InputSize];

            for (int i = 0; i < OutputSize; i++)
            {
                double delta = outputGradients[i] * Activations.Derivative(lastPreActivations[i], Activation);
                localBiasGrad[i] = delta;

                for (int j = 0; j < InputSize; j++)
                {
                    localWeightGrad[i, j] = delta * lastInputs[j];
                    inputGradients[j] += Weights[i, j] * delta;
                }
            }

            object lockTarget = syncLock ?? GRAD_LOCK;
            lock (lockTarget)
            {
                for (int i = 0; i < OutputSize; i++)
                {
                    BIAS_GRADIENTS[i] += localBiasGrad[i];
                    for (int j = 0; j < InputSize; j++)
                    {
                        WEIGHT_GRADIENTS[i, j] += localWeightGrad[i, j];
                    }
                }
            }

            return inputGradients;
        }

        public void ResetOptimizerState()
        {
            Array.Clear(M_WEIGHTS, 0, M_WEIGHTS.Length);
            Array.Clear(V_WEIGHTS, 0, V_WEIGHTS.Length);
            Array.Clear(M_BIASES, 0, M_BIASES.Length);
            Array.Clear(V_BIASES, 0, V_BIASES.Length);
        }

        public void ApplyGradients(
            double learningRate,
            int batchSize,
            OptimizerType optimizer = OptimizerType.Sgd,
            long timeStep = 1,
            double beta1 = 0.9,
            double beta2 = 0.999,
            double epsilon = 1e-8,
            double weightDecay = 0.0)
        {
            switch (optimizer)
            {
                case OptimizerType.Sgd:
                    ApplySgd(learningRate, batchSize, weightDecay);
                    break;
                case OptimizerType.SgdMomentum:
                    ApplyMomentum(learningRate, batchSize, beta1, weightDecay);
                    break;
                case OptimizerType.Nesterov:
                    ApplyNesterov(learningRate, batchSize, beta1, weightDecay);
                    break;
                case OptimizerType.RmSprop:
                    ApplyRmsprop(learningRate, batchSize, beta2, epsilon, weightDecay);
                    break;
                case OptimizerType.Adam:
                    ApplyAdam(learningRate, batchSize, timeStep, beta1, beta2, epsilon, weightDecay, false);
                    break;
                case OptimizerType.AdamW:
                    ApplyAdam(learningRate, batchSize, timeStep, beta1, beta2, epsilon, weightDecay, true);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(optimizer), optimizer, "Unsupported optimizer type.");
            }
        }

        private void ApplySgd(double learningRate, int batchSize, double weightDecay)
        {
            double invBatch = 1.0 / batchSize;
            for (int i = 0; i < OutputSize; i++)
            {
                double gBias = BIAS_GRADIENTS[i] * invBatch;
                BIAS_GRADIENTS[i] = 0.0;
                Biases[i] -= learningRate * gBias;

                for (int j = 0; j < InputSize; j++)
                {
                    double gWeight = WEIGHT_GRADIENTS[i, j] * invBatch;
                    WEIGHT_GRADIENTS[i, j] = 0.0;
                    if (weightDecay > 0.0) gWeight += weightDecay * Weights[i, j];
                    Weights[i, j] -= learningRate * gWeight;
                }
            }
        }

        private void ApplyMomentum(double learningRate, int batchSize, double momentum, double weightDecay)
        {
            double invBatch = 1.0 / batchSize;
            for (int i = 0; i < OutputSize; i++)
            {
                double gBias = BIAS_GRADIENTS[i] * invBatch;
                BIAS_GRADIENTS[i] = 0.0;
                double vb = momentum * V_BIASES[i] + gBias;
                V_BIASES[i] = vb;
                Biases[i] -= learningRate * vb;

                for (int j = 0; j < InputSize; j++)
                {
                    double gWeight = WEIGHT_GRADIENTS[i, j] * invBatch;
                    WEIGHT_GRADIENTS[i, j] = 0.0;
                    if (weightDecay > 0.0) gWeight += weightDecay * Weights[i, j];
                    double vw = momentum * V_WEIGHTS[i, j] + gWeight;
                    V_WEIGHTS[i, j] = vw;
                    Weights[i, j] -= learningRate * vw;
                }
            }
        }

        private void ApplyNesterov(double learningRate, int batchSize, double momentum, double weightDecay)
        {
            double invBatch = 1.0 / batchSize;
            for (int i = 0; i < OutputSize; i++)
            {
                double gBias = BIAS_GRADIENTS[i] * invBatch;
                BIAS_GRADIENTS[i] = 0.0;
                double vb = momentum * V_BIASES[i] + gBias;
                V_BIASES[i] = vb;
                Biases[i] -= learningRate * (gBias + momentum * vb);

                for (int j = 0; j < InputSize; j++)
                {
                    double gWeight = WEIGHT_GRADIENTS[i, j] * invBatch;
                    WEIGHT_GRADIENTS[i, j] = 0.0;
                    if (weightDecay > 0.0) gWeight += weightDecay * Weights[i, j];
                    double vw = momentum * V_WEIGHTS[i, j] + gWeight;
                    V_WEIGHTS[i, j] = vw;
                    Weights[i, j] -= learningRate * (gWeight + momentum * vw);
                }
            }
        }

        private void ApplyRmsprop(double learningRate, int batchSize, double alpha, double epsilon, double weightDecay)
        {
            double invBatch = 1.0 / batchSize;
            double oneMinusAlpha = 1.0 - alpha;
            for (int i = 0; i < OutputSize; i++)
            {
                double gBias = BIAS_GRADIENTS[i] * invBatch;
                BIAS_GRADIENTS[i] = 0.0;
                double sb = alpha * V_BIASES[i] + oneMinusAlpha * (gBias * gBias);
                V_BIASES[i] = sb;
                Biases[i] -= learningRate * gBias / (Math.Sqrt(sb) + epsilon);

                for (int j = 0; j < InputSize; j++)
                {
                    double gWeight = WEIGHT_GRADIENTS[i, j] * invBatch;
                    WEIGHT_GRADIENTS[i, j] = 0.0;
                    if (weightDecay > 0.0) gWeight += weightDecay * Weights[i, j];
                    double sw = alpha * V_WEIGHTS[i, j] + oneMinusAlpha * (gWeight * gWeight);
                    V_WEIGHTS[i, j] = sw;
                    Weights[i, j] -= learningRate * gWeight / (Math.Sqrt(sw) + epsilon);
                }
            }
        }

        private void ApplyAdam(
            double learningRate,
            int batchSize,
            long timeStep,
            double beta1,
            double beta2,
            double epsilon,
            double weightDecay,
            bool decoupledWeightDecay)
        {
            double invBatch = 1.0 / batchSize;
            double oneMinusBeta1 = 1.0 - beta1;
            double oneMinusBeta2 = 1.0 - beta2;

            double biasCorrection1 = 1.0 - Math.Pow(beta1, timeStep);
            double biasCorrection2 = 1.0 - Math.Pow(beta2, timeStep);
            double stepSize = learningRate * Math.Sqrt(biasCorrection2) / biasCorrection1;
            double decayFactor = (decoupledWeightDecay && weightDecay > 0.0) ? (1.0 - learningRate * weightDecay) : 1.0;

            for (int i = 0; i < OutputSize; i++)
            {
                double gBias = BIAS_GRADIENTS[i] * invBatch;
                BIAS_GRADIENTS[i] = 0.0;
                double mb = beta1 * M_BIASES[i] + oneMinusBeta1 * gBias;
                double vb = beta2 * V_BIASES[i] + oneMinusBeta2 * (gBias * gBias);
                M_BIASES[i] = mb;
                V_BIASES[i] = vb;
                Biases[i] -= stepSize * mb / (Math.Sqrt(vb) + epsilon);

                for (int j = 0; j < InputSize; j++)
                {
                    double gWeight = WEIGHT_GRADIENTS[i, j] * invBatch;
                    WEIGHT_GRADIENTS[i, j] = 0.0;

                    double w = Weights[i, j];
                    if (decoupledWeightDecay)
                    {
                        if (weightDecay > 0.0) w *= decayFactor;
                    }
                    else if (weightDecay > 0.0)
                    {
                        gWeight += weightDecay * w;
                    }

                    double mw = beta1 * M_WEIGHTS[i, j] + oneMinusBeta1 * gWeight;
                    double vw = beta2 * V_WEIGHTS[i, j] + oneMinusBeta2 * (gWeight * gWeight);
                    M_WEIGHTS[i, j] = mw;
                    V_WEIGHTS[i, j] = vw;
                    Weights[i, j] = w - stepSize * mw / (Math.Sqrt(vw) + epsilon);
                }
            }
        }

        public void WriteTo(BinaryWriter writer)
        {
            writer.Write((int)Type);
            WritePayload(writer);
        }

        internal void WritePayload(BinaryWriter writer)
        {
            writer.Write(InputSize);
            writer.Write(OutputSize);
            writer.Write((int)Activation);

            for (int i = 0; i < OutputSize; i++)
            {
                writer.Write(Biases[i]);
                for (int j = 0; j < InputSize; j++)
                {
                    writer.Write(Weights[i, j]);
                }
            }
        }

        internal static DenseLayer ReadPayload(BinaryReader reader)
        {
            int inputSize = reader.ReadInt32();
            int outputSize = reader.ReadInt32();
            ActivationType activation = (ActivationType)reader.ReadInt32();

            DenseLayer layer = new(inputSize, outputSize, activation);
            for (int i = 0; i < outputSize; i++)
            {
                layer.Biases[i] = reader.ReadDouble();
                for (int j = 0; j < inputSize; j++)
                {
                    layer.Weights[i, j] = reader.ReadDouble();
                }
            }
            return layer;
        }
    }
}
