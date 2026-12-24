using Excel;
using HenSQP;
using NeuralNetwork;
internal static partial class Program
{
    public static void Main()
    {
        //TestMyAlgoritm();
        //RunMilp();
        DataMilp data = GetTestMilpData();
        CreateRandomDataset(data, 5_000_000, "RandomDataset");
        RunNeuralNetwork1();
        Shutdown();
        //RunNeuralNetwork2();

        //RunNeuralNetwork3_1();
        //RunNeuralNetwork3_2();

        //RunNeuralNetwork4();
        //Shutdown();
    }

    private static void TestMyAlgoritm()
    {
        int countInput = 17;
        int countOutput = 2;
        Dataset allData;
        using (ConsoleProgressBar loadProgress = new("Чтение датасета"))
        {
            allData = ExcelData.LoadFromCsv(
                endRow: 10000,
                filePath: "results.csv",
                inputColumnsCount: countInput,
                outputColumnsCount: countOutput,
                shiftOutput: 0,
                onProgress: (cur, tot) => loadProgress.Report(cur, tot));
        }

        using ConsoleProgressBar predictProgress = new("Расчёт прогнозов");
        DataMilp data = GetTestMilpData();
        double[][] output = GetDataset(
            data,
            allData.Inputs,
            onProgress: (current, total) => predictProgress.Report(current, total, showEta: true));

        PreviewTests(allData.Targets, null, allData.Inputs.Length, output, 5);
    }

    private static DataMilp GetTestMilpData()
    {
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
        return data;
    }

    private static double[][] GetDataset(
        DataMilp data,
        double[][] inputs,
        Action<int, int>? onProgress,
        bool notifyEveryItem = false)
    {
        int total = inputs.Length;
        double[][] outputs = new double[total][];
        int completed = 0;

        Parallel.For(0, total, i =>
        {
            outputs[i] = GetHenOutput(inputs[i], data);

            if (onProgress != null)
            {
                int current = Interlocked.Increment(ref completed);
                if (notifyEveryItem || (current & 0x3FF) == 0 || current == total)
                    onProgress(current, total);
            }
        });
        return outputs;
    }
    private static readonly string[] ALL_HEADERS =
[
    "CFI", "CFJ", "CFUc", "CFUh", "C_gamma", "CA", "Ccu", "Chu",
    "Tcin", "Thin", "Thout", "Qh", "Qc", "Tcout", "FCPh", "FCPc", "delTij",
    "xArr", "sumArr", "flagArr"
];
    private static Dataset GetRandomDataset(
DataMilp data, int count,
Action<int, int>? onProgress,
bool notifyEveryItem = false)
    {
        double[][] inputs = new double[count][];
        double[][] outputs = new double[count][];
        int completed = 0;

        Parallel.For(0, count, i =>
        {
            Random localRng = new(HashCode.Combine(42, i)); // Детерминированный seed для каждой строки i
            (inputs[i], outputs[i]) = GetRandomData(data, localRng);
            //TODO убрать всё где NAN

            if (onProgress != null)
            {
                int current = Interlocked.Increment(ref completed);
                if (notifyEveryItem || (current & 0x3FF) == 0 || current == count)
                    onProgress(current, count);
            }
        });


        (List<double[]> validInputs, List<double[]> validOutputs) = RemoveNan(count, inputs, outputs);

        return new Dataset([.. validInputs], [.. validOutputs], 17, 3);
    }
    /// <summary>
    /// Фильтрация строк, где в output есть NaN (или Infinity)
    /// </summary>
    /// <param name="count"></param>
    /// <param name="inputs"></param>
    /// <param name="outputs"></param>
    /// <returns></returns>
    private static (List<double[]> validInputs, List<double[]> validOutputs) RemoveNan(int count, double[][] inputs, double[][] outputs)
    {
        List<double[]> validInputs = new(count);
        List<double[]> validOutputs = new(count);
        for (int i = 0; i < count; i++)
        {
            double[] outRow = outputs[i];
            bool hasNan = false;

            for (int j = 0; j < outRow.Length; j++)
            {
                if (double.IsNaN(outRow[j])) // или !double.IsFinite(outRow[j])
                {
                    hasNan = true;
                    break;
                }
            }

            if (!hasNan)
            {
                validInputs.Add(inputs[i]);
                validOutputs.Add(outRow);
            }
        }

        return (validInputs, validOutputs);
    }

    public static (double[] input, double[] output) GetRandomData(DataMilp templateData, Random? rng = null)
    {
        rng ??= Random.Shared;

        var templateCooler = templateData.ColdExternalUtilities[Milp.ID_COOLER];
        var templateHeater = templateData.HotExternalUtilities[Milp.ID_HEATER];

        // 1. Минимальный температурный напор delTij (в широком диапазоне)
        double delTij = NextDouble(rng, 2.0, 25.0);

        // 2. Коэффициенты теплоотдачи [кВт/(м2·К)] и стоимостные параметры
        double cfi = NextDouble(rng, 0.2, 5.0);     // input[0]
        double cfj = NextDouble(rng, 0.2, 5.0);     // input[1]
        double cfuc = NextDouble(rng, 0.2, 5.0);    // input[2]
        double cfuh = NextDouble(rng, 0.2, 5.0);    // input[3]
        double cGamma = NextDouble(rng, 0.4, 0.9);  // input[4] (показатель степени площади)
        double ca = NextDouble(rng, 100.0, 1500.0); // input[5] (стоимостной коэфф. теплообменника)
        double ccu = NextDouble(rng, 1.0, 50.0);    // input[6] (стоимость холодной утилиты)
        double chu = NextDouble(rng, 10.0, 200.0);  // input[7] (стоимость горячей утилиты)

        // 3. Границы температур с учётом ограничений R2, C2 и возможности рекуперации
        // Ограничение C2: Thout >= Tcuin + delTij
        double minAllowedThout = templateCooler.TemperatureIn + delTij + 0.5;
        // Ограничение R2: Tcout <= Thuin - delTij
        double maxAllowedTcout = templateHeater.TemperatureIn - delTij - 0.5;

        // Холодный поток: Tcin < Tcout (начинаем от условного минимума не ниже 10 °C / 283 K)
        double minPossibleTcin = Math.Max(10.0, templateCooler.TemperatureIn - 40.0);
        double maxPossibleTcin = maxAllowedTcout - 10.0;
        double tcin = NextDouble(rng, minPossibleTcin, maxPossibleTcin);
        double tcout = NextDouble(rng, tcin + 5.0, maxAllowedTcout);

        // Горячий поток: Thin > Thout, причём Thin > Tcin + delTij (для рекуперации)
        double thout = NextDouble(rng, minAllowedThout, Math.Max(minAllowedThout + 5.0, maxAllowedTcout));
        double minAllowedThin = Math.Max(thout + 5.0, tcin + delTij + 2.0);
        double maxAllowedThin = Math.Max(minAllowedThin + 10.0, templateHeater.TemperatureIn + 50.0);
        double thin = NextDouble(rng, minAllowedThin, maxAllowedThin);

        // 4. Потоковые теплоёмкости FCP [кВт/К] и согласованные тепловые нагрузки Q [кВт]
        double fcph = NextDouble(rng, 0.1, 10.0);
        double fcpc = NextDouble(rng, 0.1, 10.0);

        // Строгое соблюдение теплового баланса Q = FCP * |Tin - Tout|
        double qh = fcph * (thin - thout);
        double qc = fcpc * (tcout - tcin);

        double[] input =
        [
            cfi, cfj, cfuc, cfuh,
            cGamma, ca, ccu, chu,
            tcin, thin, thout,
            qh, qc, tcout,
            fcph, fcpc, delTij
        ];

        // 5. Создание локальных копий для потокобезопасного расчёта
        ExternalUtility cooler = new(
            templateCooler.Name,
            templateCooler.TemperatureIn,
            templateCooler.TemperatureOut,
            input[2],
            input[6]);

        ExternalUtility heater = new(
            templateHeater.Name,
            templateHeater.TemperatureIn,
            templateHeater.TemperatureOut,
            input[3],
            input[7]);

        ConfigEbst configEbst = templateData.Ebst;
        configEbst.CGamma = input[4];
        configEbst.CostCoeff = input[5];
        configEbst.MinDeltaT = input[16];

        Point p = new(0, 0, 0, 0, 0, 0);
        var srcHot = templateData.HotStreams[p.HotStream].Divisions[p.HotDivision].Stages[p.HotStage];
        var srcCold = templateData.ColdStreams[p.ColdStream].Divisions[p.ColdDivision].Stages[p.ColdStage];

        StageInDivision hotPoint = new(srcHot.Stage, srcHot.Division, templateData.HotStreams[p.HotStream])
        {
            WaterEquivalent = input[0],
            TemperatureIn = input[9],
            TemperatureOut = input[10],
            HeatLoad = input[11],
            HeatCapacity = input[14]
        };

        StageInDivision coldPoint = new(srcCold.Stage, srcCold.Division, templateData.ColdStreams[p.ColdStream])
        {
            WaterEquivalent = input[1],
            TemperatureIn = input[8],
            HeatLoad = input[12],
            TemperatureOut = input[13],
            HeatCapacity = input[15]
        };

        DataMilp localData = new(
            configEbst,
            templateData.HotStreams,
            templateData.ColdStreams,
            [heater],
            [cooler]);

        double heatLoadRecuperator = Math.Min(hotPoint.HeatLoad, coldPoint.HeatLoad);
        double subColdT = Milp.GetSubTemperature(coldPoint, heatLoadRecuperator, true);
        double subHotT = Milp.GetSubTemperature(hotPoint, heatLoadRecuperator, false);

        double deltaT1 = subHotT - coldPoint.TemperatureIn;
        double deltaT2 = hotPoint.TemperatureIn - subColdT;
        if (deltaT2 > deltaT1)
        {
            subHotT = configEbst.MinDeltaT + coldPoint.TemperatureIn;
            heatLoadRecuperator = hotPoint.HeatCapacity * (hotPoint.TemperatureIn - subHotT);
        }
        else
        {
            subColdT = hotPoint.TemperatureIn - configEbst.MinDeltaT;
            heatLoadRecuperator = coldPoint.HeatCapacity * (subColdT - coldPoint.TemperatureIn);
        }

        EBST ebst = new(configEbst);
        HenOptimizationData dataOptimization = new(ebst, localData, hotPoint, coldPoint);
        HenOptimization henOptimization = new(dataOptimization);
        HenOptimization.OptimResult result = henOptimization.HEN_optim_EBST(heatLoadRecuperator);

        return (input, [result.XEbst![0], result.SumEbst, (int)result.Exitflag]);
    }

    private static double NextDouble(Random rng, double min, double max)
        => min >= max ? min : min + rng.NextDouble() * (max - min);

    public static double[] GetHenOutput(double[] input, DataMilp templateData)
    {
        if (input == null)
            throw new ArgumentNullException(nameof(input));

        // Локальные копии утилит и конфига для исключения гонок между потоками
        var templateCooler = templateData.ColdExternalUtilities[Milp.ID_COOLER];
        var templateHeater = templateData.HotExternalUtilities[Milp.ID_HEATER];

        ExternalUtility cooler = new(
            templateCooler.Name,
            templateCooler.TemperatureIn,
            templateCooler.TemperatureOut,
            input[2],
            input[6]);

        ExternalUtility heater = new(
            templateHeater.Name,
            templateHeater.TemperatureIn,
            templateHeater.TemperatureOut,
            input[3],
            input[7]);

        ConfigEbst configEbst = templateData.Ebst;
        configEbst.CGamma = input[4];
        configEbst.CostCoeff = input[5];
        configEbst.MinDeltaT = input[16];

        // Локальные копии точек потоков
        Point p = new(0, 0, 0, 0, 0, 0);
        var srcHot = templateData.HotStreams[p.HotStream].Divisions[p.HotDivision].Stages[p.HotStage];
        var srcCold = templateData.ColdStreams[p.ColdStream].Divisions[p.ColdDivision].Stages[p.ColdStage];

        StageInDivision hotPoint = new(srcHot.Stage, srcHot.Division, templateData.HotStreams[p.HotStream])
        {
            WaterEquivalent = input[0],
            TemperatureIn = input[9],
            TemperatureOut = input[10],
            HeatLoad = input[11],
            HeatCapacity = input[14]
        };

        StageInDivision coldPoint = new(srcCold.Stage, srcCold.Division, templateData.ColdStreams[p.ColdStream])
        {
            WaterEquivalent = input[1],
            TemperatureIn = input[8],
            HeatLoad = input[12],
            TemperatureOut = input[13],
            HeatCapacity = input[15]
        };

        DataMilp localData = new(
            configEbst,
            templateData.HotStreams,
            templateData.ColdStreams,
            [heater],
            [cooler]);

        double heatLoadRecuperator = Math.Min(hotPoint.HeatLoad, coldPoint.HeatLoad);
        double subColdT = Milp.GetSubTemperature(coldPoint, heatLoadRecuperator, true);
        double subHotT = Milp.GetSubTemperature(hotPoint, heatLoadRecuperator, false);

        double deltaT1 = subHotT - coldPoint.TemperatureIn;
        double deltaT2 = hotPoint.TemperatureIn - subColdT;
        if (deltaT2 > deltaT1)
        {
            subHotT = configEbst.MinDeltaT + coldPoint.TemperatureIn;
            heatLoadRecuperator = hotPoint.HeatCapacity * (hotPoint.TemperatureIn - subHotT);
        }
        else
        {
            subColdT = hotPoint.TemperatureIn - configEbst.MinDeltaT;
            heatLoadRecuperator = coldPoint.HeatCapacity * (subColdT - coldPoint.TemperatureIn);
        }

        EBST ebst = new(configEbst);
        HenOptimizationData dataOptimization = new(ebst, localData, hotPoint, coldPoint);
        HenOptimization henOptimization = new(dataOptimization);
        HenOptimization.OptimResult result = henOptimization.HEN_optim_EBST(heatLoadRecuperator);

        return [result.XEbst![0], result.SumEbst/*, (int)result.Exitflag*/];
    }

    private static readonly string[] INPUT_NAMES = ["CFI", "CFJ", "CFUc", "CFUh", "C_gamma", "CA", "Ccu", "Chu", "Tcin", "Thin", "Thout", "Qh", "Qc", "Tcout", "FCPh", "FCPc", "delTij"];
    private static readonly string[] OUTPUT_NAMES = ["xArr", "sumArr"];
    private static void CreateRandomDataset(DataMilp data, int count, string filename)
    {
        Dataset allData;
        using (ConsoleProgressBar loadProgress = new("Генерация датасета"))
        {
            allData = GetRandomDataset(
                data,
                count,
                onProgress: (cur, tot) => loadProgress.Report(cur, tot));
        }

        using (ConsoleProgressBar saveProgress = new("Сохранение в CSV"))
        {
            ExcelData.SaveDatasetToCsv(
                allData,
                filename,
                ALL_HEADERS,
                onProgress: (cur, tot) => saveProgress.Report(cur, tot));
        }
        Message.Normal($"Датасет создан");
    }
    private static void RunNeuralNetwork1()
    {
        const string MODEL_NAME = "RandomDataset";
        Logger.Set(MODEL_NAME);
        int countInput = 17;
        int countOutput = 2;
        (Dataset trainData,Dataset testData) = LoadDataset("RandomDataset.csv", countInput, countOutput);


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
        (Dataset trainData, Dataset testData) = LoadDataset("results.csv", 17, 2);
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
        (Dataset trainData, Dataset testData) = LoadDataset("results.csv", 17, 1);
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
        (Dataset trainData, Dataset testData) = LoadDataset("results.csv", 17, 1, 1);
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
        (Dataset trainData, Dataset testData) = LoadDataset("results.csv", 17, 2);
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
