using Excel;
using HenSQP;
using NeuralNetwork;

internal static partial class Program
{
    private const string CSV = "deltaT_5.csv";
    private static readonly string[] INPUT_NAMES = ["CFI", "CFJ", "CFUc", "CFUh", "C_gamma", "CA", "Ccu", "Chu", "Tcin", "Thin", "Thout", "Qh", "Qc", "Tcout", "FCPh", "FCPc"];
    private static readonly string[] OUTPUT_NAMES = ["xArr", "sumArr"];
    public static void Main()
    {
        // 1. Сначала сгенерируйте новый датасет в Кельвинах и обучите модель с нуля (удалив старые deltaT_5.csv и папку deltaT_5_NN1):
        DataMilp data = GetTestMilpData();
        CreateRandomDataset(data, 1_000_000, CSV);
        //RunNeuralNetwork1();

        // 2. Затем запустите сравнение в MILP:
        //RunMilp();
        //Shutdown();
    }

    private static void TestMyAlgoritm()
    {
        Dataset allData;
        using (ConsoleProgressBar loadProgress = new("Чтение датасета"))
        {
            allData = ExcelData.LoadFromCsv(
                endRow: 10000,
                filePath: "results.csv",
                inputColumnsCount: INPUT_NAMES.Length,
                outputColumnsCount: OUTPUT_NAMES.Length,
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

        // Единая температурная шкала (Кельвины), совпадающая с RunMilp()
        ExternalUtility[] hotExternalUtilities = [new("Hot", 627, 626, 2.5, 100)];
        ExternalUtility[] coldExternalUtilities = [new("Cold", 303, 315, 1, 10)];

        return new DataMilp(ebst, hotStreams, coldStreams, hotExternalUtilities, coldExternalUtilities);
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

    private static Dataset GetRandomDataset(
        DataMilp data,
        int count,
        Action<int, int>? onProgress,
        bool notifyEveryItem = false)
    {
        List<double[]> validInputs = new(count);
        List<double[]> validOutputs = new(count);

        int totalGenerated = 0;
        int batchSeedOffset = 0;

        while (validInputs.Count < count)
        {
            int remaining = count - validInputs.Count;
            // Генерируем с небольшим запасом, если часть строк отбраковывается, но не больше remaining
            int batchSize = totalGenerated == 0 ? count : remaining;

            double[][] batchInputs = new double[batchSize][];
            double[][] batchOutputs = new double[batchSize][];

            int currentValidBase = validInputs.Count;
            int batchValidAdded = 0;

            Parallel.For(0, batchSize, i =>
            {
                // Детерминированный сид для каждого сгенерированного примера
                int sampleIndex = batchSeedOffset + i;
                Random localRng = new(HashCode.Combine(42, sampleIndex));
                (batchInputs[i], batchOutputs[i]) = GetRandomData(data, localRng);

                // Проверяем валидность сразу для точного прогресс-бара
                bool isValid = true;
                double[] outRow = batchOutputs[i];
                for (int j = 0; j < outRow.Length; j++)
                {
                    if (!double.IsFinite(outRow[j]))
                    {
                        isValid = false;
                        break;
                    }
                }

                if (isValid && onProgress != null)
                {
                    int added = Interlocked.Increment(ref batchValidAdded);
                    int currentTotalValid = Math.Min(count, currentValidBase + added);
                    if (notifyEveryItem || (currentTotalValid & 0x3FF) == 0 || currentTotalValid == count)
                        onProgress(currentTotalValid, count);
                }
            });

            totalGenerated += batchSize;
            batchSeedOffset += batchSize;

            for (int i = 0; i < batchSize && validInputs.Count < count; i++)
            {
                double[] outRow = batchOutputs[i];
                bool valid = true;
                for (int j = 0; j < outRow.Length; j++)
                {
                    if (!double.IsFinite(outRow[j]))
                    {
                        valid = false;
                        break;
                    }
                }

                if (valid)
                {
                    validInputs.Add(batchInputs[i]);
                    validOutputs.Add(outRow);
                }
            }
        }

        double validPercent = totalGenerated > 0 ? (validInputs.Count * 100.0) / totalGenerated : 0.0;
        Message.Normal($"Собрано ровно {validInputs.Count} валидных примеров из {totalGenerated} попыток ({validPercent:F2}%)");

        return new Dataset([.. validInputs], [.. validOutputs], INPUT_NAMES.Length, OUTPUT_NAMES.Length);
    }

    private static (List<double[]> validInputs, List<double[]> validOutputs) RemoveNotValid(
            int count,
            double[][] inputs,
            double[][] outputs)
    {
        List<double[]> validInputs = new(count);
        List<double[]> validOutputs = new(count);
        for (int i = 0; i < count; i++)
        {
            double[] outRow = outputs[i];
            bool valid = true;

            for (int j = 0; j < outRow.Length; j++)
            {
                if (!double.IsFinite(outRow[j]))
                {
                    valid = false;
                    break;
                }
            }

            if (valid)
            {
                validInputs.Add(inputs[i]);
                validOutputs.Add(outRow);
            }
        }

        double validPercent = count > 0 ? (validInputs.Count * 100.0) / count : 0.0;
        Message.Normal($"Валидных примеров добавлено: {validInputs.Count} из {count} ({validPercent:F2}%)");

        return (validInputs, validOutputs);
    }

    public static (double[] input, double[] output) GetRandomData(DataMilp templateData, Random? rng = null)
    {
        rng ??= Random.Shared;

        var templateCooler = templateData.ColdExternalUtilities[Milp.ID_COOLER];
        var templateHeater = templateData.HotExternalUtilities[Milp.ID_HEATER];

        double delTij = 5.0;

        // 1. Коэффициенты теплоотдачи [кВт/(м2·К)] и стоимостные параметры с запасом под реальные MILP-данные
        double cfi = NextDouble(rng, 0.2, 5.0);       // input[0]
        double cfj = NextDouble(rng, 0.2, 5.0);       // input[1]
        double cfuc = NextDouble(rng, 0.2, 5.0);      // input[2]
        double cfuh = NextDouble(rng, 0.2, 5.0);      // input[3]
        double cGamma = NextDouble(rng, 0.55, 0.99);  // input[4] (покрывает CGamma = 0.65)
        double ca = NextDouble(rng, 250.0, 2500.0);   // input[5] (покрывает CostCoeff = 380)
        double ccu = NextDouble(rng, 1.0, 100.0);     // input[6] (покрывает Ccu = 10)
        double chu = NextDouble(rng, 50.0, 350.0);    // input[7] (покрывает Chu = 100)

        // 2. Широкие границы температур в Кельвинах (от 275 K до 900 K)
        // Привязываем нижнюю границу Thout и верхнюю Tcout к температурам утилит из templateData, 
        // чтобы не плодить заведомо неразрешимые задачи (нарушение ограничений C2 и R2), 
        // но разрешаем самим потокам варьироваться в широком диапазоне:
        double coolerTin = templateCooler.TemperatureIn; // например, 303 K (или задайте константу, например 280.0)
        double heaterTin = templateHeater.TemperatureIn; // например, 627 K (или задайте константу, например 850.0)

        double minAllowedThout = coolerTin + delTij + 0.1;
        double maxAllowedTcout = heaterTin - delTij - 0.1;

        double minPossibleTcin = 275.0; // ~2 °C (ниже температуры холодильника — допустимо)
        double maxPossibleTcin = maxAllowedTcout - 5.0;
        double tcin = NextDouble(rng, minPossibleTcin, maxPossibleTcin);
        double tcout = NextDouble(rng, tcin + 1.0, maxAllowedTcout);

        double thout = NextDouble(rng, minAllowedThout, maxAllowedTcout);
        double minAllowedThin = Math.Max(thout + 1.0, tcin + delTij + 0.5);
        double maxAllowedThin = 900.0; // ~627 °C (выше температуры нагревателя — допустимо)
        double thin = NextDouble(rng, minAllowedThin, maxAllowedThin);

        // 3. Логарифмическое сэмплирование FCP, чтобы покрыть и малые потоки, и изотермические (dT = 1 K, Q = 33020 кВт)
        double fcph = NextLogDouble(rng, 0.05, 40000.0);
        double fcpc = NextLogDouble(rng, 0.05, 40000.0);

        double maxQh = Math.Min(45000.0, fcph * (thin - thout));
        double maxQc = Math.Min(45000.0, fcpc * (tcout - tcin));

        double qh = maxQh * NextDouble(rng, 0.1, 1.0);
        double qc = maxQc * NextDouble(rng, 0.1, 1.0);

        fcph = qh / (thin - thout);
        fcpc = qc / (tcout - tcin);

        double[] input =
        [
            cfi, cfj, cfuc, cfuh,
            cGamma, ca, ccu, chu,
            tcin, thin, thout,
            qh, qc, tcout,
            fcph, fcpc
        ];

        // 4. Создание локальных копий для потокобезопасного расчёта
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
        //configEbst.MinDeltaT = input[16];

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
        if (result.Exitflag is not ExitflagType.Success) result.SumEbst = double.NaN;
        return (input, [result.XEbst![0], result.SumEbst]);
    }
    private static double NextDouble(Random rng, double min, double max)
        => min >= max ? min : min + rng.NextDouble() * (max - min);

    private static double NextLogDouble(Random rng, double min, double max)
    {
        double logMin = Math.Log(min);
        double logMax = Math.Log(max);
        return Math.Exp(logMin + rng.NextDouble() * (logMax - logMin));
    }

    public static double[] GetHenOutput(double[] input, DataMilp templateData)
    {
        if (input == null)
            throw new ArgumentNullException(nameof(input));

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
        if (input.Length > 16)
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
        if (result.Exitflag is not ExitflagType.Success) result.SumEbst = double.NaN;
        return [result.XEbst![0], result.SumEbst/*, (int)result.Exitflag*/];
    }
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
                [.. INPUT_NAMES, .. OUTPUT_NAMES],
                onProgress: (cur, tot) => saveProgress.Report(cur, tot));
        }
        Message.Normal($"Датасет создан");
    }
    private static void RunNeuralNetwork1()
    {
        const string MODEL_NAME = "deltaT_5_NN1";
        Logger.Set(MODEL_NAME);
        (Dataset trainData,Dataset testData) = LoadDataset(CSV, INPUT_NAMES.Length, OUTPUT_NAMES.Length);
        NeuralNetModel model = new ModelBuilder(inputSize: INPUT_NAMES.Length, MODEL_NAME)
            .WithSeed(42)
            .WithExecutionDevice(ExecutionDevice.CpuAndGpu)
            .AddMishLayer(128)
            .AddSwishLayer(128)
            .AddSwishLayer(64)
            .AddLinearOutput(OUTPUT_NAMES.Length)
            .Build();

        TryContinueTrain(model, trainData, 80, 2048);
        Test(testData, model, INPUT_NAMES, OUTPUT_NAMES);
    }
}
