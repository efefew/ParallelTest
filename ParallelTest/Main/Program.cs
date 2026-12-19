using Excel;
using NeuralNetwork;
using System.Globalization;
using ILGPU.IR.Values;

internal static partial class Program
{
    public static void Main()
    {
        RunNeuralNetwork();
        //RunMilp();
    }

    public static void RunNeuralNetwork()
    {
        string filePath = "results.csv";
        DatasetLoadResult allData;

        using (ConsoleProgressBar loadProgress = new("Чтение датасета"))
        {
            allData = ExcelDataLoader.LoadFromCsv(
                filePath: filePath,
                inputColumnsCount: 17,
                outputColumnsCount: 2,
                onProgress: (cur, tot) => loadProgress.Report(cur, tot));
        }

        (DatasetLoadResult trainData, DatasetLoadResult testData) = allData.ShuffleAndSplit(testRatio: 0.2, seed: 42);
        Console.WriteLine($"Загружено примеров: всего={allData.SampleCount}, train={trainData.SampleCount}, test={testData.SampleCount}");

        string modelName = "hen_surrogate_model";
        Train(trainData.Inputs, trainData.Targets, modelName);
        Test(testData.Inputs, testData.Targets, modelName, ["xArr", "sumArr"]);
    }

    public static (NeuralNet model, DataScaler inScaler, DataScaler outScaler) Load(string modelName)
    {
        NeuralNet loadedModel = NeuralNet.Load($"{modelName}.nn");
        DataScaler loadedInScaler = DataScaler.Load($"input_{modelName}.bin");
        DataScaler loadedOutScaler = DataScaler.Load($"target_{modelName}.bin");
        return (loadedModel, loadedInScaler, loadedOutScaler);
    }
    public static double[] Run(double[] input, string modelName)
    {
        (NeuralNet model, DataScaler inScaler, DataScaler outScaler) = Load(modelName);
        double[][] normInputs = inScaler.Transform([input]);
        double[][] normPreds =  CalculateTests(model, normInputs);
        return outScaler.InverseTransform(normPreds[0]);
    }
    public static double[] Run(double[] input, NeuralNet model, DataScaler inScaler, DataScaler outScaler)
    {
        double[][] normInputs = inScaler.Transform([input]);
        double[][] normPreds =  CalculateTests(model, normInputs);
        return outScaler.InverseTransform(normPreds[0]);
    }
    private static void Test(double[][] inputs, double[][] targets, string modelName,  string[] outputNames, int previewCount = 5 )
    {
        (NeuralNet model, DataScaler inScaler, DataScaler outScaler) = Load(modelName);

        double[][] normInputs = inScaler.Transform(inputs);
        double[][] normPreds = CalculateTests(model, normInputs);

        PreviewTests(targets, outScaler, inputs.Length, normPreds, previewCount);
        SaveTest(inputs, targets, normPreds, outScaler, modelName, outputNames);
    }

    private static double[][] CalculateTests(NeuralNet model, double[][] normInputs)
    {
        using ConsoleProgressBar predictProgress = new("Расчёт прогнозов");
        double[][] normPreds = model.PredictBatch(
            normInputs,
            onProgress: (current, total) => predictProgress.Report(current, total, showEta: true));

        return normPreds;
    }

    private static void PreviewTests(double[][] targets, DataScaler loadedOutScaler, int sampleCount, double[][] normPreds, int previewCount)
    {
        int outputCount = targets[0].Length;
        double[] sumAbsError = new double[outputCount];
        double[] sumSqError = new double[outputCount];
        double[] maxAbsError = new double[outputCount];
        double[] sumRelErrorPct = new double[outputCount];
        int[] validRelCount = new int[outputCount];
        previewCount = Math.Min(5, sampleCount);
        Console.WriteLine($"\n--- Примеры прогнозов (первые {previewCount} из {sampleCount}) ---");

        for (int i = 0; i < sampleCount; i++)
        {
            double[] realPred = loadedOutScaler.InverseTransform(normPreds[i]);
            double[] actual = targets[i];

            for (int j = 0; j < outputCount; j++)
            {
                double diff = realPred[j] - actual[j];
                double absErr = Math.Abs(diff);

                sumAbsError[j] += absErr;
                sumSqError[j] += diff * diff;
                if (absErr > maxAbsError[j])
                    maxAbsError[j] = absErr;

                if (Math.Abs(actual[j]) > 1e-9)
                {
                    sumRelErrorPct[j] += (absErr / Math.Abs(actual[j])) * 100.0;
                    validRelCount[j]++;
                }
            }

            if (i < previewCount)
            {
                Console.WriteLine($"[{i}] Прогноз: [{FormatVector(realPred)}] | Эталон: [{FormatVector(actual)}]");
            }
        }

        Console.WriteLine($"\n--- Итоговые метрики качества на тестовой выборке ({sampleCount} примеров) ---");
        double totalMse = 0.0;
        double totalMae = 0.0;

        for (int j = 0; j < outputCount; j++)
        {
            double mae = sumAbsError[j] / sampleCount;
            double rmse = Math.Sqrt(sumSqError[j] / sampleCount);
            double mape = validRelCount[j] > 0 ? sumRelErrorPct[j] / validRelCount[j] : 0.0;

            totalMse += sumSqError[j] / sampleCount;
            totalMae += mae;

            Console.WriteLine(
                $"Выход #{j + 1}: MAE = {mae:F4} | RMSE = {rmse:F4} | MaxErr = {maxAbsError[j]:F4} | MAPE = {mape:F2}%");
        }

        Console.WriteLine($"Общий средний MAE: {(totalMae / outputCount):F4} | Общий MSE: {(totalMse / outputCount):F4}");
    }

    private static void SaveTest(double[][] inputs, double[][] targets, double[][] normPreds, DataScaler loadedOutScaler, string modelName, string[] outputNames)
    {
        double[][] realPreds = new double[normPreds.Length][];
        for (int i = 0; i < normPreds.Length; i++)
            realPreds[i] = loadedOutScaler.InverseTransform(normPreds[i]);

        string reportPath = $"{modelName}_test_report.csv";
        using (ConsoleProgressBar exportProgress = new("Экспорт отчёта CSV"))
        {
            TestReportExporter.ExportToCsv(
                filePath: reportPath,
                inputs: inputs,
                actualTargets: targets,
                predictedTargets: realPreds,
                delimiter: ';',
                outputNames: outputNames,
                onProgress: (cur, tot) => exportProgress.Report(cur, tot));
        }

        Console.WriteLine($"Подробный отчёт сохранён в файл: {reportPath}");
    }

    private static string FormatVector(double[] values)
    {
        string[] parts = new string[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            parts[i] = values[i].ToString("F3", CultureInfo.InvariantCulture);
        }
        return string.Join(", ", parts);
    }

    private static void Train(double[][] inputs, double[][] targets, string modelName)
    {
        int countInput = inputs[0].Length;
        int countOutput = targets[0].Length;
        GetDataScalers(inputs, targets, modelName, out double[][] scaledInputs, out double[][] scaledTargets);

        NeuralNet model = new ModelBuilder(inputSize: countInput)
            .WithSeed(42)
            .WithExecutionDevice(ExecutionDevice.CpuAndGpu)
            .AddMishLayer(128)
            .AddSwishLayer(128)
            .AddSwishLayer(64)
            .AddLinearOutput(countOutput)
            .Build();

        ModelCheckpoint checkpoint = new(model, modelName);

        RunTrain(scaledInputs, scaledTargets, model, checkpoint, 80, 2048, 0.002);
    }

    private static void RunTrain(double[][] scaledInputs, double[][] scaledTargets, NeuralNet model, ModelCheckpoint checkpoint, int totalEpochs, int batchSize, double learningRate)
    {
        using (ConsoleProgressBar trainProgress = new("Обучение модели"))
        {
            model.Fit(
                inputs: scaledInputs,
                targets: scaledTargets,
                epochs: totalEpochs,
                learningRate: learningRate,
                batchSize: batchSize,
                onBatchEnd: (epoch, epochs, batch, totalBatches, batchLoss) =>
                {
                    trainProgress.ReportTrainingStep(epoch, epochs, batch, totalBatches, batchLoss, checkpoint.BestLoss);
                },
                onEpochEnd: (epoch, loss) =>
                {
                    checkpoint.OnEpochEnd(epoch, loss);
                },
                shuffleEachEpoch: true,
                optimizer: OptimizerType.Adam,
                seed: 42,
                minLearningRate: 0.00005);
        }

        Console.WriteLine($"Чекпоинт: лучшая модель сохранена на эпохе {checkpoint.BestEpoch} (Best Loss = {checkpoint.BestLoss:F6}, сохранений: {checkpoint.SaveCount}).");
    }

    private static void GetDataScalers(double[][] inputs, double[][] targets, string modelName, out double[][] scaledInputs, out double[][] scaledTargets)
    {
        int countInput = inputs[0].Length;
        int countOutput = targets[0].Length;
        DataScaler inputScaler = new(featureCount: countInput, ScalingMode.MinMaxMinusOneToOne);
        DataScaler targetScaler = new(featureCount: countOutput, ScalingMode.MinMaxZeroToOne);

        scaledInputs = inputScaler.FitTransform(inputs);
        scaledTargets = targetScaler.FitTransform(targets);
        inputScaler.Save($"input_{modelName}.bin");
        targetScaler.Save($"target_{modelName}.bin");
    }
}
