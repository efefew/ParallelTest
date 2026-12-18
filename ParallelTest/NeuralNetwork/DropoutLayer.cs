using System;
using System.IO;

namespace NeuralNetwork
{
    /// <summary>
    /// Слой Inverted Dropout для регуляризации и борьбы с переобучением.
    /// Во время предсказания (isTraining = false) пропускает сигнал без изменений.
    /// </summary>
    public sealed class DropoutLayer : ILayer
    {
        public LayerType Type => LayerType.Dropout;
        public int InputSize { get; }
        public int OutputSize => InputSize;
        public double DropRate { get; }

        public DropoutLayer(int size, double dropRate)
        {
            if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
            if (dropRate < 0.0 || dropRate >= 1.0)
                throw new ArgumentOutOfRangeException(nameof(dropRate), "Drop rate must be in [0, 1).");

            InputSize = size;
            DropRate = dropRate;
        }

        public double[] Forward(double[] inputs, bool useParallel = true, bool isTraining = false, Random random = null)
        {
            if (!isTraining || DropRate <= 0.0)
            {
                double[] copy = new double[InputSize];
                Array.Copy(inputs, copy, InputSize);
                return copy;
            }

            double[] preAct = new double[InputSize];
            double[] outputs = new double[InputSize];
            ForwardWithCache(inputs, preAct, outputs, isTraining: true, random: random);
            return outputs;
        }

        public void ForwardWithCache(
            double[] inputs,
            double[] preActivations,
            double[] outputs,
            bool isTraining = true,
            Random random = null)
        {
            if (!isTraining || DropRate <= 0.0)
            {
                for (int i = 0; i < InputSize; i++)
                {
                    preActivations[i] = 1.0;
                    outputs[i] = inputs[i];
                }
                return;
            }

            double scale = 1.0 / (1.0 - DropRate);
            Random rng = random ?? new Random();

            for (int i = 0; i < InputSize; i++)
            {
                double mask = rng.NextDouble() >= DropRate ? scale : 0.0;
                preActivations[i] = mask;
                outputs[i] = inputs[i] * mask;
            }
        }

        public double[] BackwardAndAccumulate(
            double[] lastInputs,
            double[] lastPreActivations,
            double[] outputGradients,
            object syncLock = null)
        {
            double[] inputGradients = new double[InputSize];
            for (int i = 0; i < InputSize; i++)
            {
                inputGradients[i] = outputGradients[i] * lastPreActivations[i];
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
        }

        public void ResetOptimizerState()
        {
        }

        public void WriteTo(BinaryWriter writer)
        {
            writer.Write((int)Type);
            writer.Write(InputSize);
            writer.Write(DropRate);
        }

        internal static DropoutLayer ReadPayload(BinaryReader reader)
        {
            int size = reader.ReadInt32();
            double dropRate = reader.ReadDouble();
            return new DropoutLayer(size, dropRate);
        }
    }
}
