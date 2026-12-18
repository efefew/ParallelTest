using System;
using System.IO;

namespace NeuralNetwork
{
    public enum LayerType
    {
        Dense = 0,
        Dropout = 1,
        BatchNorm = 2,
        LayerNorm = 3,
        Residual = 4
    }

    public interface ILayer
    {
        LayerType Type { get; }
        int InputSize { get; }
        int OutputSize { get; }

        double[] Forward(double[] inputs, bool useParallel = true, bool isTraining = false, Random random = null);

        void ForwardWithCache(
            double[] inputs,
            double[] preActivations,
            double[] outputs,
            bool isTraining = true,
            Random random = null);

        double[] BackwardAndAccumulate(
            double[] lastInputs,
            double[] lastPreActivations,
            double[] outputGradients,
            object syncLock = null);

        void ApplyGradients(
            double learningRate,
            int batchSize,
            OptimizerType optimizer = OptimizerType.SGD,
            long timeStep = 1,
            double beta1 = 0.9,
            double beta2 = 0.999,
            double epsilon = 1e-8,
            double weightDecay = 0.0);

        void ResetOptimizerState();

        void WriteTo(BinaryWriter writer);
    }
}
