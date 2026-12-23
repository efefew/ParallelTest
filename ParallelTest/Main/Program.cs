using Accord;
using DocumentFormat.OpenXml.Wordprocessing;
using Excel;
using HenSQP;
using NeuralNetwork;
using SixLabors.Fonts.Unicode;
using System.Data;
internal static partial class Program
{
    public static void Main()
    {
        //TestMyAlgoritm();
        RunMilp();
        //RunNeuralNetwork1();
        //RunNeuralNetwork2();

        //RunNeuralNetwork3_1();
        //RunNeuralNetwork3_2();

        //RunNeuralNetwork4();
        //Shutdown();
    }

    private static void TestMyAlgoritm()
    {
        const string MODEL_NAME = "1";
        int countInput = 17;
        int countOutput = 3;
        Dataset allData;
        using (ConsoleProgressBar loadProgress = new("Чтение датасета"))
        {
            allData = ExcelDataLoader.LoadFromCsv(
                endRow: 100000,
                filePath: "results.csv",
                inputColumnsCount: countInput,
                outputColumnsCount: countOutput,
                shiftOutput: 0,
                onProgress: (cur, tot) => loadProgress.Report(cur, tot));
        }
        NeuralNet model = new ModelBuilder(inputSize: countInput, MODEL_NAME)
                .WithSeed(42)
                .WithExecutionDevice(ExecutionDevice.CpuAndGpu)
                .AddMishLayer(128)
                .AddSwishLayer(128)
                .AddSwishLayer(64)
                .AddLinearOutput(countOutput)
                .Build();

        using ConsoleProgressBar predictProgress = new("Расчёт прогнозов");
        ConfigEbst ebst = new(5, 0.65, 1, 0, 380, 0);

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
        ExternalUtility[] hotExternalUtilities = [new("Hot", 230, 200, 1, 1)];
        ExternalUtility[] coldExternalUtilities = [new("Cold", 80, 90, 1, 1)];

        DataMilp data = new(ebst, hotStreams, coldStreams, hotExternalUtilities, coldExternalUtilities);
        double[][] normPreds = PredictBatch(
            data,
            allData.Inputs,
            false,
            onProgress: (current, total) => predictProgress.Report(current, total, showEta: true));

        PreviewTests(allData.Targets, null, allData.Inputs.Length, normPreds, 5);
    }

    private static double[][] PredictBatch(DataMilp data, double[][] inputs, bool parallel, Action<int, int> onProgress = null)
    {
        if (inputs == null)
            throw new ArgumentNullException(nameof(inputs));

        int total = inputs.Length;
        if (total == 0)
            return Array.Empty<double[]>();

        return PredictBatchOnCpu(data, inputs, parallel, onProgress);
    }
    private static double[][] PredictBatchOnCpu(
    DataMilp data,
    double[][] inputs,
    bool parallel,
    Action<int, int>? onProgress,
    bool notifyEveryItem = false)
    {
        int total = inputs.Length;
        double[][] outputs = new double[total][];

        if (parallel && total > 1)
        {
            int localCompleted = 0;
            Parallel.For(0, total, i =>
            {
                outputs[i] = Predict(inputs[i], data);

                if (onProgress != null)
                {
                    int current = Interlocked.Increment(ref localCompleted);
                    if (notifyEveryItem || (current & 0x3FF) == 0 || current == total)
                    {
                        onProgress(current, total);
                    }
                }
            });
        }
        else
        {
            for (int i = 0; i < total; i++)
            {
                outputs[i] = Predict(inputs[i], data);
                if (onProgress != null && (notifyEveryItem || ((i + 1) & 0x3FF) == 0 || i + 1 == total))
                {
                    onProgress(i + 1, total);
                }
            }
        }

        return outputs;
    }
    public static double[] Predict(double[] input, DataMilp data)
    {
        if (input == null)
            throw new ArgumentNullException(nameof(input));
        var cooler = data.ColdExternalUtilities[Milp.ID_COOLER];
        var heater = data.HotExternalUtilities[Milp.ID_HEATER];

        Point p = new(0, 0, 0, 0, 0, 0);
        StageInDivision hotPoint = data.HotStreams[p.HotStream].Divisions[p.HotDivision].Stages[p.HotStage];
        StageInDivision coldPoint = data.ColdStreams[p.ColdStream].Divisions[p.ColdDivision].Stages[p.ColdStage];

        hotPoint.WaterEquivalent = input[0];
        coldPoint.WaterEquivalent = input[1];
        cooler.HeatTransferCoefficient = input[2];
        heater.HeatTransferCoefficient = input[3];
        data.Ebst.CGamma = input[4];
        data.Ebst.CostCoeff = input[5];
        cooler.Cost = input[6];
        heater.Cost = input[7];
        coldPoint.TemperatureIn = input[8];
        hotPoint.TemperatureIn = input[9];
        hotPoint.TemperatureOut = input[10];
        hotPoint.HeatLoad = input[11];
        coldPoint.HeatLoad = input[12];
        coldPoint.TemperatureOut = input[13];
        hotPoint.HeatCapacity = input[14];
        coldPoint.HeatCapacity = input[15];
        data.Ebst.MinDeltaT = input[16];

        double heatLoadRecuperator = Math.Min(hotPoint.HeatLoad, coldPoint.HeatLoad);
        double subColdT = Milp.GetSubTemperature(coldPoint, heatLoadRecuperator, true);
        double subHotT = Milp.GetSubTemperature(hotPoint, heatLoadRecuperator, false);

        double deltaT1 = subHotT - coldPoint.TemperatureIn;
        double deltaT2 = hotPoint.TemperatureIn - subColdT;
        if (deltaT2 > deltaT1)
        {
            subHotT = data.Ebst.MinDeltaT + coldPoint.TemperatureIn;
            heatLoadRecuperator = hotPoint.HeatCapacity * (hotPoint.TemperatureIn - subHotT);
        }
        else
        {
            subColdT = hotPoint.TemperatureIn - data.Ebst.MinDeltaT;
            heatLoadRecuperator = coldPoint.HeatCapacity * (subColdT - coldPoint.TemperatureIn);
        }
        //double maxQ = Math.Min(hotPoint.HeatLoad, coldPoint.HeatLoad) - ConfigEbst.TOLERANCE_CONSTR;
        //heatLoadRecuperator = Math.Clamp(heatLoadRecuperator, 1e-5, Math.Max(1e-5, maxQ * 0.5));


        EBST ebst = new(data.Ebst);
        HenOptimizationData dataOptimization = new(ebst, data, hotPoint, coldPoint);
        HenOptimization henOptimization = new(dataOptimization);
        HenOptimization.OptimResult result = henOptimization.HEN_optim_EBST(heatLoadRecuperator);
        double[] output = [result.XEbst![0], result.SumEbst, (int)result.Exitflag];
        return output;
    }
    private static readonly string[] INPUT_NAMES = ["CFI", "CFJ", "CFUc", "CFUh", "C_gamma", "CA", "Ccu", "Chu", "Tcin","Thin","Thout", "Qh","Qc","Tcout","FCPh","FCPc","delTij"];
    private static readonly string[] OUTPUT_NAMES = ["xArr", "sumArr"];
    private static void RunNeuralNetwork1()
    {
        const string MODEL_NAME = "1";
        Logger.Set(MODEL_NAME);
        int countInput = 17;
        int countOutput = 2;
        (Dataset trainData,Dataset testData) = LoadDataset("results.csv", countInput, countOutput);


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
