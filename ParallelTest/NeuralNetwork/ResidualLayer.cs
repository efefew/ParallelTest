using System;
using System.IO;

namespace NeuralNetwork
{
    /// <summary>
    /// Остаточный блок (ResNet-блок с Skip Connection): Output = Activation2(Dense2(Dense1(Input)) + Input).
    /// Позволяет строить глубокие сети без затухания градиентов.
    /// </summary>
    public sealed class ResidualLayer : ILayer
    {
        public LayerType Type => LayerType.Residual;
        public int InputSize { get; }
        public int OutputSize => InputSize;
        public ActivationType HiddenActivation { get; }
        public ActivationType OutputActivation { get; }

        private readonly DenseLayer _dense1;
        private readonly DenseLayer _dense2Linear;

        public ResidualLayer(
            int size,
            ActivationType hiddenActivation,
            ActivationType outputActivation,
            Random random)
        {
            if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
            InputSize = size;
            HiddenActivation = hiddenActivation;
            OutputActivation = outputActivation;

            _dense1 = new DenseLayer(size, size, hiddenActivation, random);
            _dense2Linear = new DenseLayer(size, size, ActivationType.Linear, random);
        }

        private ResidualLayer(
            int size,
            ActivationType hiddenActivation,
            ActivationType outputActivation,
            DenseLayer dense1,
            DenseLayer dense2Linear)
        {
            InputSize = size;
            HiddenActivation = hiddenActivation;
            OutputActivation = outputActivation;
            _dense1 = dense1;
            _dense2Linear = dense2Linear;
        }

        public double[] Forward(double[] inputs, bool useParallel = true, bool isTraining = false, Random random = null)
        {
            double[] h1 = _dense1.Forward(inputs, useParallel);
            double[] h2 = _dense2Linear.Forward(h1, useParallel);

            double[] outputs = new double[InputSize];
            for (int i = 0; i < InputSize; i++)
            {
                outputs[i] = Activations.Activate(h2[i] + inputs[i], OutputActivation);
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
            double[] z1 = new double[InputSize];
            double[] a1 = new double[InputSize];
            _dense1.ForwardWithCache(inputs, z1, a1);

            double[] z2 = new double[InputSize];
            _dense2Linear.ForwardWithCache(a1, z2, z2);

            for (int i = 0; i < InputSize; i++)
            {
                double sum = z2[i] + inputs[i];
                preActivations[i] = sum;
                outputs[i] = Activations.Activate(sum, OutputActivation);
            }
        }

        public double[] BackwardAndAccumulate(
            double[] lastInputs,
            double[] lastPreActivations,
            double[] outputGradients,
            object syncLock = null)
        {
            double[] z1 = new double[InputSize];
            double[] a1 = new double[InputSize];
            _dense1.ForwardWithCache(lastInputs, z1, a1);

            double[] gradAfterSkip = new double[InputSize];
            for (int i = 0; i < InputSize; i++)
            {
                gradAfterSkip[i] = outputGradients[i] * Activations.Derivative(lastPreActivations[i], OutputActivation);
            }

            double[] gradA1 = _dense2Linear.BackwardAndAccumulate(a1, gradAfterSkip, gradAfterSkip, syncLock);
            double[] gradBranchInput = _dense1.BackwardAndAccumulate(lastInputs, z1, gradA1, syncLock);

            double[] totalInputGrad = new double[InputSize];
            for (int i = 0; i < InputSize; i++)
            {
                totalInputGrad[i] = gradBranchInput[i] + gradAfterSkip[i];
            }
            return totalInputGrad;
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
            _dense1.ApplyGradients(learningRate, batchSize, optimizer, timeStep, beta1, beta2, epsilon, weightDecay);
            _dense2Linear.ApplyGradients(learningRate, batchSize, optimizer, timeStep, beta1, beta2, epsilon, weightDecay);
        }

        public void ResetOptimizerState()
        {
            _dense1.ResetOptimizerState();
            _dense2Linear.ResetOptimizerState();
        }

        public void WriteTo(BinaryWriter writer)
        {
            writer.Write((int)Type);
            writer.Write(InputSize);
            writer.Write((int)HiddenActivation);
            writer.Write((int)OutputActivation);
            _dense1.WritePayload(writer);
            _dense2Linear.WritePayload(writer);
        }

        internal static ResidualLayer ReadPayload(BinaryReader reader)
        {
            int size = reader.ReadInt32();
            ActivationType hiddenAct = (ActivationType)reader.ReadInt32();
            ActivationType outAct = (ActivationType)reader.ReadInt32();
            DenseLayer d1 = DenseLayer.ReadPayload(reader);
            DenseLayer d2 = DenseLayer.ReadPayload(reader);
            return new ResidualLayer(size, hiddenAct, outAct, d1, d2);
        }
    }
}
