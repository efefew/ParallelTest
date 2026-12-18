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

        private readonly double[] GAMMA_GRAD;
        private readonly double[] BETA_GRAD;
        private readonly double[] M_GAMMA;
        private readonly double[] V_GAMMA;
        private readonly double[] M_BETA;
        private readonly double[] V_BETA;
        private readonly object LOCK = new();

        public LayerNormLayer(int size, double epsilon = 1e-5)
        {
            if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
            InputSize = size;
            Epsilon = epsilon;

            Gamma = new double[size];
            Beta = new double[size];
            GAMMA_GRAD = new double[size];
            BETA_GRAD = new double[size];
            M_GAMMA = new double[size];
            V_GAMMA = new double[size];
            M_BETA = new double[size];
            V_BETA = new double[size];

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
            object? syncLock = null)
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

            object targetLock = syncLock ?? LOCK;
            lock (targetLock)
            {
                for (int i = 0; i < n; i++)
                {
                    GAMMA_GRAD[i] += outputGradients[i] * lastPreActivations[i];
                    BETA_GRAD[i] += outputGradients[i];
                }
            }

            return inputGradients;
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
            double invBatch = 1.0 / batchSize;

            if (optimizer is OptimizerType.Adam or OptimizerType.AdamW)
            {
                double bc1 = 1.0 - Math.Pow(beta1, timeStep);
                double bc2 = 1.0 - Math.Pow(beta2, timeStep);
                double step = learningRate * Math.Sqrt(bc2) / bc1;

                for (int i = 0; i < InputSize; i++)
                {
                    double gg = GAMMA_GRAD[i] * invBatch;
                    double gb = BETA_GRAD[i] * invBatch;
                    GAMMA_GRAD[i] = 0.0;
                    BETA_GRAD[i] = 0.0;

                    M_GAMMA[i] = beta1 * M_GAMMA[i] + (1.0 - beta1) * gg;
                    V_GAMMA[i] = beta2 * V_GAMMA[i] + (1.0 - beta2) * gg * gg;
                    Gamma[i] -= step * M_GAMMA[i] / (Math.Sqrt(V_GAMMA[i]) + epsilon);

                    M_BETA[i] = beta1 * M_BETA[i] + (1.0 - beta1) * gb;
                    V_BETA[i] = beta2 * V_BETA[i] + (1.0 - beta2) * gb * gb;
                    Beta[i] -= step * M_BETA[i] / (Math.Sqrt(V_BETA[i]) + epsilon);
                }
            }
            else
            {
                for (int i = 0; i < InputSize; i++)
                {
                    Gamma[i] -= learningRate * (GAMMA_GRAD[i] * invBatch);
                    Beta[i] -= learningRate * (BETA_GRAD[i] * invBatch);
                    GAMMA_GRAD[i] = 0.0;
                    BETA_GRAD[i] = 0.0;
                }
            }
        }

        public void ResetOptimizerState()
        {
            Array.Clear(M_GAMMA, 0, M_GAMMA.Length);
            Array.Clear(V_GAMMA, 0, V_GAMMA.Length);
            Array.Clear(M_BETA, 0, M_BETA.Length);
            Array.Clear(V_BETA, 0, V_BETA.Length);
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
            LayerNormLayer layer = new(size, eps);

            for (int i = 0; i < size; i++)
            {
                layer.Gamma[i] = reader.ReadDouble();
                layer.Beta[i] = reader.ReadDouble();
            }
            return layer;
        }
    }
}
