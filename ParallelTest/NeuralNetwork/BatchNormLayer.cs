using System;
using System.IO;

namespace NeuralNetwork
{
    /// <summary>
    /// Слой пакетной нормализации (Batch Normalization 1D) с обучаемыми параметрами масштаба (Gamma) и сдвига (Beta).
    /// </summary>
    public sealed class BatchNormLayer : ILayer
    {
        public LayerType Type => LayerType.BatchNorm;
        public int InputSize { get; }
        public int OutputSize => InputSize;
        public double Momentum { get; }
        public double Epsilon { get; }

        public double[] Gamma { get; }
        public double[] Beta { get; }
        public double[] RunningMean { get; }
        public double[] RunningVar { get; }

        private readonly double[] _gammaGrad;
        private readonly double[] _betaGrad;
        private readonly double[] _mGamma;
        private readonly double[] _vGamma;
        private readonly double[] _mBeta;
        private readonly double[] _vBeta;
        private readonly object _lock = new object();

        public BatchNormLayer(int size, double momentum = 0.9, double epsilon = 1e-5)
        {
            if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
            InputSize = size;
            Momentum = momentum;
            Epsilon = epsilon;

            Gamma = new double[size];
            Beta = new double[size];
            RunningMean = new double[size];
            RunningVar = new double[size];

            _gammaGrad = new double[size];
            _betaGrad = new double[size];
            _mGamma = new double[size];
            _vGamma = new double[size];
            _mBeta = new double[size];
            _vBeta = new double[size];

            for (int i = 0; i < size; i++)
            {
                Gamma[i] = 1.0;
                RunningVar[i] = 1.0;
            }
        }

        public double[] Forward(double[] inputs, bool useParallel = true, bool isTraining = false, Random random = null)
        {
            double[] outputs = new double[InputSize];
            for (int i = 0; i < InputSize; i++)
            {
                double xHat = (inputs[i] - RunningMean[i]) / Math.Sqrt(RunningVar[i] + Epsilon);
                outputs[i] = Gamma[i] * xHat + Beta[i];
            }
            return outputs;
        }

        public void ForwardWithCache(
            double[] inputs,
            double[] preActivations,
            double[] outputs,
            bool isTraining = true,
            Random random = null)
        {
            if (isTraining)
            {
                lock (_lock)
                {
                    for (int i = 0; i < InputSize; i++)
                    {
                        double diff = inputs[i] - RunningMean[i];
                        RunningMean[i] = Momentum * RunningMean[i] + (1.0 - Momentum) * inputs[i];
                        RunningVar[i] = Momentum * RunningVar[i] + (1.0 - Momentum) * (diff * diff);
                    }
                }
            }

            for (int i = 0; i < InputSize; i++)
            {
                double invStd = 1.0 / Math.Sqrt(RunningVar[i] + Epsilon);
                double xHat = (inputs[i] - RunningMean[i]) * invStd;
                preActivations[i] = xHat;
                outputs[i] = Gamma[i] * xHat + Beta[i];
            }
        }

        public double[] BackwardAndAccumulate(
            double[] lastInputs,
            double[] lastPreActivations,
            double[] outputGradients,
            object syncLock = null)
        {
            double[] inputGradients = new double[InputSize];
            object targetLock = syncLock ?? _lock;

            lock (targetLock)
            {
                for (int i = 0; i < InputSize; i++)
                {
                    double dy = outputGradients[i];
                    _gammaGrad[i] += dy * lastPreActivations[i];
                    _betaGrad[i] += dy;

                    double invStd = 1.0 / Math.Sqrt(RunningVar[i] + Epsilon);
                    inputGradients[i] = dy * Gamma[i] * invStd;
                }
            }

            return inputGradients;
        }

        public void ApplyGradients(
            double learningRate,
            int batchSize,
            OptimizerType optimizer = OptimizerType.SGD,
            long timeStep = 1,
            double beta1 = 0.9,
            double beta2 = 0.999,
            double epsilon = 1e-8,
            double weightDecay = 0.0)
        {
            double invBatch = 1.0 / batchSize;

            if (optimizer == OptimizerType.Adam || optimizer == OptimizerType.AdamW)
            {
                double bc1 = 1.0 - Math.Pow(beta1, timeStep);
                double bc2 = 1.0 - Math.Pow(beta2, timeStep);
                double step = learningRate * Math.Sqrt(bc2) / bc1;

                for (int i = 0; i < InputSize; i++)
                {
                    double gg = _gammaGrad[i] * invBatch;
                    double gb = _betaGrad[i] * invBatch;
                    _gammaGrad[i] = 0.0;
                    _betaGrad[i] = 0.0;

                    _mGamma[i] = beta1 * _mGamma[i] + (1.0 - beta1) * gg;
                    _vGamma[i] = beta2 * _vGamma[i] + (1.0 - beta2) * gg * gg;
                    Gamma[i] -= step * _mGamma[i] / (Math.Sqrt(_vGamma[i]) + epsilon);

                    _mBeta[i] = beta1 * _mBeta[i] + (1.0 - beta1) * gb;
                    _vBeta[i] = beta2 * _vBeta[i] + (1.0 - beta2) * gb * gb;
                    Beta[i] -= step * _mBeta[i] / (Math.Sqrt(_vBeta[i]) + epsilon);
                }
            }
            else
            {
                for (int i = 0; i < InputSize; i++)
                {
                    Gamma[i] -= learningRate * (_gammaGrad[i] * invBatch);
                    Beta[i] -= learningRate * (_betaGrad[i] * invBatch);
                    _gammaGrad[i] = 0.0;
                    _betaGrad[i] = 0.0;
                }
            }
        }

        public void ResetOptimizerState()
        {
            Array.Clear(_mGamma, 0, _mGamma.Length);
            Array.Clear(_vGamma, 0, _vGamma.Length);
            Array.Clear(_mBeta, 0, _mBeta.Length);
            Array.Clear(_vBeta, 0, _vBeta.Length);
        }

        public void WriteTo(BinaryWriter writer)
        {
            writer.Write((int)Type);
            writer.Write(InputSize);
            writer.Write(Momentum);
            writer.Write(Epsilon);

            for (int i = 0; i < InputSize; i++)
            {
                writer.Write(Gamma[i]);
                writer.Write(Beta[i]);
                writer.Write(RunningMean[i]);
                writer.Write(RunningVar[i]);
            }
        }

        internal static BatchNormLayer ReadPayload(BinaryReader reader)
        {
            int size = reader.ReadInt32();
            double momentum = reader.ReadDouble();
            double eps = reader.ReadDouble();
            BatchNormLayer layer = new BatchNormLayer(size, momentum, eps);

            for (int i = 0; i < size; i++)
            {
                layer.Gamma[i] = reader.ReadDouble();
                layer.Beta[i] = reader.ReadDouble();
                layer.RunningMean[i] = reader.ReadDouble();
                layer.RunningVar[i] = reader.ReadDouble();
            }
            return layer;
        }
    }
}
