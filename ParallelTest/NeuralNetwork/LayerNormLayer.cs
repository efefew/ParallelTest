using System;
using System.IO;

namespace NeuralNetwork
{
    /// <summary>
    /// Слой нормализации по признакам одного примера (Layer Normalization) — не зависит от размера батча.
    /// </summary>
    public sealed class LayerNormLayer : ILayer
    {
        public LayerType Type => LayerType.LayerNorm;
        public int InputSize { get; }
        public int OutputSize => InputSize;
        public double Epsilon { get; }

        public double[] Gamma { get; }
        public double[] Beta { get; }

        private readonly double[] _gammaGrad;
        private readonly double[] _betaGrad;
        private readonly double[] _mGamma;
        private readonly double[] _vGamma;
        private readonly double[] _mBeta;
        private readonly double[] _vBeta;
        private readonly object _lock = new object();

        public LayerNormLayer(int size, double epsilon = 1e-5)
        {
            if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
            InputSize = size;
            Epsilon = epsilon;

            Gamma = new double[size];
            Beta = new double[size];
            _gammaGrad = new double[size];
            _betaGrad = new double[size];
            _mGamma = new double[size];
            _vGamma = new double[size];
            _mBeta = new double[size];
            _vBeta = new double[size];

            for (int i = 0; i < size; i++)
                Gamma[i] = 1.0;
        }

        public double[] Forward(double[] inputs, bool useParallel = true, bool isTraining = false, Random random = null)
        {
            double[] preAct = new double[InputSize];
            double[] outputs = new double[InputSize];
            ForwardWithCache(inputs, preAct, outputs, isTraining: false);
            return outputs;
        }

        public void ForwardWithCache(
            double[] inputs,
            double[] preActivations,
            double[] outputs,
            bool isTraining = true,
            Random random = null)
        {
            double mean = 0.0;
            for (int i = 0; i < InputSize; i++)
                mean += inputs[i];
            mean /= InputSize;

            double variance = 0.0;
            for (int i = 0; i < InputSize; i++)
            {
                double d = inputs[i] - mean;
                variance += d * d;
            }
            variance /= InputSize;

            double invStd = 1.0 / Math.Sqrt(variance + Epsilon);
            for (int i = 0; i < InputSize; i++)
            {
                double xHat = (inputs[i] - mean) * invStd;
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
            int n = InputSize;
            double mean = 0.0;
            for (int i = 0; i < n; i++)
                mean += lastInputs[i];
            mean /= n;

            double variance = 0.0;
            for (int i = 0; i < n; i++)
            {
                double d = lastInputs[i] - mean;
                variance += d * d;
            }
            variance /= n;
            double invStd = 1.0 / Math.Sqrt(variance + Epsilon);

            double sumDxHat = 0.0;
            double sumDxHatXHat = 0.0;
            double[] dxHat = new double[n];

            for (int i = 0; i < n; i++)
            {
                dxHat[i] = outputGradients[i] * Gamma[i];
                sumDxHat += dxHat[i];
                sumDxHatXHat += dxHat[i] * lastPreActivations[i];
            }

            double[] inputGradients = new double[n];
            for (int i = 0; i < n; i++)
            {
                inputGradients[i] = (invStd / n) * (n * dxHat[i] - sumDxHat - lastPreActivations[i] * sumDxHatXHat);
            }

            object targetLock = syncLock ?? _lock;
            lock (targetLock)
            {
                for (int i = 0; i < n; i++)
                {
                    _gammaGrad[i] += outputGradients[i] * lastPreActivations[i];
                    _betaGrad[i] += outputGradients[i];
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
            writer.Write(Epsilon);

            for (int i = 0; i < InputSize; i++)
            {
                writer.Write(Gamma[i]);
                writer.Write(Beta[i]);
            }
        }

        internal static LayerNormLayer ReadPayload(BinaryReader reader)
        {
            int size = reader.ReadInt32();
            double eps = reader.ReadDouble();
            LayerNormLayer layer = new LayerNormLayer(size, eps);

            for (int i = 0; i < size; i++)
            {
                layer.Gamma[i] = reader.ReadDouble();
                layer.Beta[i] = reader.ReadDouble();
            }
            return layer;
        }
    }
}
