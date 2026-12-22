using Excel;
using NeuralNetwork;
internal static partial class Program
{
    public static void Main()
    {
        RunMilp();
        //RunNeuralNetwork1();
        //RunNeuralNetwork2();
        
        //RunNeuralNetwork3_1();
        //RunNeuralNetwork3_2();
        
        //RunNeuralNetwork4();
        //Shutdown();
    }

    private static readonly string[] INPUT_NAMES = ["CFI", "CFJ", "CFUc", "CFUh", "C_gamma", "CA", "Ccu", "Chu", "Tcin","Thin","Thout", "Qh","Qc","Tcout","FCPh","FCPc","delTij"];
    private static readonly string[] OUTPUT_NAMES = ["xArr", "sumArr"];
    private static void RunNeuralNetwork1()
    {
        const string MODEL_NAME = "1";
        Logger.Set(MODEL_NAME);
        (Dataset trainData,Dataset testData) = LoadDataset("results.csv", 17, 2);
        int countInput = trainData.Inputs[0].Length;
        int countOutput = trainData.Targets[0].Length;

        NeuralNet model = new ModelBuilder(inputSize: countInput, MODEL_NAME)
            .WithSeed(42)
            .WithExecutionDevice(ExecutionDevice.CpuAndGpu)
            .AddMishLayer(128)
            .AddSwishLayer(128)
            .AddSwishLayer(64)
            .AddLinearOutput(countOutput)
            .Build();

        (double[][] scaledInputs, double[][] scaledTargets) = GetDataScalers(trainData.Inputs, trainData.Targets, model);
        Train(scaledInputs, scaledTargets, model, 80, 2048, 0.002, 0.00005);
        Test(testData, model, INPUT_NAMES, OUTPUT_NAMES);
    }
    private static void RunNeuralNetwork2()
    {
        const string MODEL_NAME = "2";
        Logger.Set(MODEL_NAME);
        Message.Log("Больше размер модели, эпох, батчей. Минимальный learningRate");
        (Dataset trainData,Dataset testData) = LoadDataset("results.csv", 17, 2);
        int countInput = trainData.Inputs[0].Length;
        int countOutput = trainData.Targets[0].Length;

        NeuralNet model = new ModelBuilder(inputSize: countInput, MODEL_NAME)
            .WithSeed(42)
            .WithExecutionDevice(ExecutionDevice.CpuAndGpu)
            .AddMishLayer(256)
            .AddSwishLayer(256)
            .AddSwishLayer(128)
            .AddSwishLayer(64)
            .AddLinearOutput(countOutput)
            .Build();

        (double[][] scaledInputs, double[][] scaledTargets) = GetDataScalers(trainData.Inputs, trainData.Targets, model);
        Train(scaledInputs, scaledTargets, model, 200, 4096, 0.002, 0.00001);
        Test(testData, model, INPUT_NAMES, OUTPUT_NAMES);
    }
    private static void RunNeuralNetwork3_1()
    {
        const string MODEL_NAME = "3_1";
        Logger.Set(MODEL_NAME);
        Message.Log("Разделить обучение на две независимые модели. Часть 1");
        (Dataset trainData,Dataset testData) = LoadDataset("results.csv", 17, 1);
        int countInput = trainData.Inputs[0].Length;
        int countOutput = trainData.Targets[0].Length;

        NeuralNet model = new ModelBuilder(inputSize: countInput, MODEL_NAME)
            .WithSeed(42)
            .WithExecutionDevice(ExecutionDevice.CpuAndGpu)
            .AddMishLayer(128)
            .AddSwishLayer(128)
            .AddSwishLayer(64)
            .AddLinearOutput(countOutput)
            .Build();

        (double[][] scaledInputs, double[][] scaledTargets) = GetDataScalers(trainData.Inputs, trainData.Targets, model);
        Train(scaledInputs, scaledTargets, model, 100, 2048, 0.002, 0.00001);
        Test(testData, model, INPUT_NAMES, OUTPUT_NAMES);
    }
    private static void RunNeuralNetwork3_2()
    {
        const string MODEL_NAME = "3_2";
        Logger.Set(MODEL_NAME);
        Message.Log("Разделить обучение на две независимые модели. Часть 2");
        (Dataset trainData,Dataset testData) = LoadDataset("results.csv", 17, 1, 1);
        int countInput = trainData.Inputs[0].Length;
        int countOutput = trainData.Targets[0].Length;

        NeuralNet model = new ModelBuilder(inputSize: countInput, MODEL_NAME)
            .WithSeed(42)
            .WithExecutionDevice(ExecutionDevice.CpuAndGpu)
            .AddMishLayer(128)
            .AddSwishLayer(128)
            .AddSwishLayer(64)
            .AddLinearOutput(countOutput)
            .Build();

        (double[][] scaledInputs, double[][] scaledTargets) = GetDataScalers(trainData.Inputs, trainData.Targets, model);
        Train(scaledInputs, scaledTargets, model, 100, 2048, 0.002, 0.00001);
        Test(testData, model, INPUT_NAMES, OUTPUT_NAMES);
    }
    private static void RunNeuralNetwork4()
    {
        const string MODEL_NAME = "4";
        Logger.Set(MODEL_NAME);
        Message.Log("Больше эпох.");
        (Dataset trainData,Dataset testData) = LoadDataset("results.csv", 17, 2);
        int countInput = trainData.Inputs[0].Length;
        int countOutput = trainData.Targets[0].Length;

        NeuralNet model = new ModelBuilder(inputSize: countInput, MODEL_NAME)
            .WithSeed(42)
            .WithExecutionDevice(ExecutionDevice.CpuAndGpu)
            .AddMishLayer(128)
            .AddSwishLayer(128)
            .AddSwishLayer(64)
            .AddLinearOutput(countOutput)
            .Build();

        (double[][] scaledInputs, double[][] scaledTargets) = GetDataScalers(trainData.Inputs, trainData.Targets, model);
        Train(scaledInputs, scaledTargets, model, 200, 2048, 0.002, 0.00001);
        Test(testData, model, INPUT_NAMES, OUTPUT_NAMES);
    }
}
