using Accord.IO;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.OpenCL;
using NeuralNetwork;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;

internal static class Program
{
    public static void Main()
    {
        RunNeuralNetwork();
        //RunMILP();
    }

    private static void RunMILP()
    {
        ConfigEBST ebst = new(5, 0.65, 1, 0, 380, 0);

        double[] hotDivisions = [0.24, 0.34, 0.3, 0.12];
        FullEnergyStream[] hotStreams =
        [
            new(0.81, 503, 308, 66.4, [0.33, 0.67], hotDivisions),
            new(1.78, 426, 425, 33020, [0.51, 0.49], hotDivisions),
            new(1.62, 382, 381, 12870, [0.62, 0.38], hotDivisions)
        ];

        double[] coldDivisions = [0.3, 0.44, 0.26];
        FullEnergyStream[] coldStreams =
        [
            new(0.72, 323, 503, 49.1, [0.43, 0.57], coldDivisions),
            new(1.91, 408, 409, 18413.1, [0.59, 0.41], coldDivisions),
            new(1.76, 391, 392, 18498.4, [0.65, 0.35], coldDivisions),
            new(1.84, 353, 354, 16347.9, [0.66, 0.34], coldDivisions)
        ];

        ExternalUtility[] hotExternalUtilities = [new("Hot", 627, 626, 2.5, 100)];
        ExternalUtility[] coldExternalUtilities = [new("Cold", 303, 315, 1, 10)];

        DataMILP data = new(ebst, hotStreams, coldStreams, hotExternalUtilities, coldExternalUtilities);
        /*Message.Normal(MILP.RunParallel(data).ToString(CultureInfo.InvariantCulture));*/
        Tests.CompareTestTimes(100, RunParallelCPU, RunParallelGPU, Run);
        return;

        void RunParallelGPU() => GpuHeatTransferSolver.RunParallelGPU(data);
        void Run() => MILP.Run(data);
        void RunParallelCPU() => MILP.RunParallelCPU(data);
    }

    public static void RunNeuralNetwork()
    {
        double[][] rawInputs =
        [
                [20.0,  100.0],
                [50.0,  500.0],
                [80.0, 1200.0],
                [120.0, 2500.0]
        ];
        double[][] rawTargets =
        [
                [10.0,  0.2, 150.0],
                [25.0,  0.5, 420.0],
                [40.0,  0.8, 890.0],
                [65.0,  1.2, 1600.0]
        ];
        string modelPath = "xor_model";

        Learn(rawInputs, rawTargets, modelPath);
        Test(modelPath);
    }

    private static void Test(string modelPath)
    {
        (DataScaler loadedOutScaler, double[] normPred) = Run(modelPath, [80.0, 1200.0]);
        double[] realPred = loadedOutScaler.InverseTransform(normPred);
        Console.WriteLine($"Predicted (real scale): [{realPred[0]:F2}, {realPred[1]:F3}, {realPred[2]:F2}]");
    }

    private static void Learn(double[][] rawInputs, double[][] rawTargets, string modelName)
    {
        int countInput = rawInputs[0].Length;
        int countOutput = rawTargets[0].Length;

        DataScaler inputScaler = new DataScaler(featureCount: countInput, ScalingMode.MinMaxMinusOneToOne);
        DataScaler targetScaler = new DataScaler(featureCount: countOutput, ScalingMode.MinMaxZeroToOne);

        double[][] scaledInputs = inputScaler.FitTransform(rawInputs);
        double[][] scaledTargets = targetScaler.FitTransform(rawTargets);


        NeuralNet model = new ModelBuilder(inputSize: countInput)
            .WithSeed(42)
            .WithParallelExecution(true)
            .AddMishLayer(16)
            .AddSwishLayer(16)
            .AddSigmoidOutput(countOutput)
            .Build();

        model.Fit(
            inputs: scaledInputs,
            targets: scaledTargets,
            epochs: 3000,
            learningRate: 0.02,
            batchSize: 4,
            onEpochEnd: (epoch, loss) =>
            {
                if (epoch % 500 == 0)
                    Console.WriteLine($"Epoch {epoch}: Loss = {loss:F6}");
            });

        model.Save($"{modelName}.nn");
        inputScaler.Save($"input_{modelName}.bin");
        targetScaler.Save($"target_{modelName}.bin");
    }

    private static (DataScaler, double[]) Run(string modelName, double[] rawSample)
    {
        NeuralNet loadedModel = NeuralNet.Load($"{modelName}.nn");
        DataScaler loadedInScaler = DataScaler.Load($"input_{modelName}.bin");
        DataScaler loadedOutScaler = DataScaler.Load($"target_{modelName}.bin");


        double[] newSample = { 80.0, 1200.0 };
        double[] normSample = loadedInScaler.Transform(newSample);
        double[] normPred = loadedModel.Predict(normSample);
        return (loadedOutScaler, normPred);
    }
}