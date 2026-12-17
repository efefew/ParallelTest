using System;
using System.IO;
using System.Threading.Tasks;

namespace NeuralNetwork
{
    public class DenseLayer
    {
        private const int ParallelThreshold = 64;

        public int InputSize { get; }
        public int OutputSize { get; }
        public ActivationType Activation { get; }

        public double[,] Weights { get; }
        public double[] Biases { get; }

        private readonly double[,] _weightGradients;
        private readonly double[] _biasGradients;
        private readonly object _gradLock = new object();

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

            _weightGradients = new double[outputSize, inputSize];
            _biasGradients = new double[outputSize];
        }

        private void InitializeWeights(Random random)
        {
            double stdDev = (Activation == ActivationType.ReLU ||
                             Activation == ActivationType.Swish ||
                             Activation == ActivationType.Mish)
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

        public double[] Forward(double[] inputs, bool useParallel = true)
        {
            return Forward(inputs, out _, useParallel);
        }

        public double[] Forward(double[] inputs, out double[] preActivations, bool useParallel = true)
        {
            if (inputs == null || inputs.Length != InputSize)
                throw new ArgumentException($"Expected input length {InputSize}.", nameof(inputs));

            double[] preAct = new double[OutputSize];
            double[] outputs = new double[OutputSize];

            if (useParallel && OutputSize >= ParallelThreshold)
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

        public void ForwardWithCache(double[] inputs, double[] preActivations, double[] outputs)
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
            object syncLock = null)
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

            object lockTarget = syncLock ?? _gradLock;
            lock (lockTarget)
            {
                for (int i = 0; i < OutputSize; i++)
                {
                    _biasGradients[i] += localBiasGrad[i];
                    for (int j = 0; j < InputSize; j++)
                    {
                        _weightGradients[i, j] += localWeightGrad[i, j];
                    }
                }
            }

            return inputGradients;
        }

        public void ApplyGradients(double learningRate, int batchSize)
        {
            double scale = learningRate / batchSize;

            for (int i = 0; i < OutputSize; i++)
            {
                Biases[i] -= scale * _biasGradients[i];
                _biasGradients[i] = 0.0;

                for (int j = 0; j < InputSize; j++)
                {
                    Weights[i, j] -= scale * _weightGradients[i, j];
                    _weightGradients[i, j] = 0.0;
                }
            }
        }

        internal void WriteTo(BinaryWriter writer)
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

        internal static DenseLayer ReadFrom(BinaryReader reader)
        {
            int inputSize = reader.ReadInt32();
            int outputSize = reader.ReadInt32();
            ActivationType activation = (ActivationType)reader.ReadInt32();

            DenseLayer layer = new DenseLayer(inputSize, outputSize, activation);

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
