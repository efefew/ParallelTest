using Excel;
using NeuralNetwork;

internal static partial class Program
{
    private static void RunNeuralNetwork2()
    {
        const string MODEL_NAME = "deltaT_5_NN2";
        Logger.Set(MODEL_NAME);
        Message.Log("Больше размер модели, эпох, батчей. Минимальный learningRate");
        (Dataset trainData, Dataset testData) = LoadDataset(CSV, INPUT_NAMES.Length, OUTPUT_NAMES.Length);
        NeuralNetModel model = new ModelBuilder(inputSize: INPUT_NAMES.Length, MODEL_NAME)
            .WithSeed(42)
            .WithExecutionDevice(ExecutionDevice.CpuAndGpu)
            .AddMishLayer(256)
            .AddSwishLayer(256)
            .AddSwishLayer(128)
            .AddSwishLayer(64)
            .AddLinearOutput(OUTPUT_NAMES.Length)
            .Build();

        TryContinueTrain(model, trainData, 200, 4096);
        Test(testData, model, INPUT_NAMES, OUTPUT_NAMES);
    }
    private static void RunNeuralNetwork3_1()
    {
        const string MODEL_NAME = "deltaT_5_NN3_1";
        Logger.Set(MODEL_NAME);
        Message.Log("Разделить обучение на две независимые модели. Часть 1");
        (Dataset trainData, Dataset testData) = LoadDataset(CSV, INPUT_NAMES.Length, 1);
        NeuralNetModel model = new ModelBuilder(inputSize: INPUT_NAMES.Length, MODEL_NAME)
            .WithSeed(42)
            .WithExecutionDevice(ExecutionDevice.CpuAndGpu)
            .AddMishLayer(128)
            .AddSwishLayer(128)
            .AddSwishLayer(64)
            .AddLinearOutput(OUTPUT_NAMES.Length)
            .Build();

        TryContinueTrain(model, trainData, 100, 2048);
        Test(testData, model, INPUT_NAMES, OUTPUT_NAMES);
    }
    private static void RunNeuralNetwork3_2()
    {
        const string MODEL_NAME = "deltaT_5_NN3_2";
        Logger.Set(MODEL_NAME);
        Message.Log("Разделить обучение на две независимые модели. Часть 2");
        (Dataset trainData, Dataset testData) = LoadDataset(CSV, INPUT_NAMES.Length, 1, 1);
        NeuralNetModel model = new ModelBuilder(inputSize: INPUT_NAMES.Length, MODEL_NAME)
            .WithSeed(42)
            .WithExecutionDevice(ExecutionDevice.CpuAndGpu)
            .AddMishLayer(128)
            .AddSwishLayer(128)
            .AddSwishLayer(64)
            .AddLinearOutput(OUTPUT_NAMES.Length)
            .Build();

        TryContinueTrain(model, trainData, 100, 2048);
        Test(testData, model, INPUT_NAMES, OUTPUT_NAMES);
    }
}
