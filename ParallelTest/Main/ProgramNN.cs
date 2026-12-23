using System.Globalization;
using Excel;
using NeuralNetwork;

internal static partial class Program
{
    private static void Shutdown()
    {
        System.Diagnostics.Process.Start("shutdown", "/s /f /t 10");
    }
    public static (DataScaler inScaler, DataScaler outScaler) Load(NeuralNet model)
    {
        DataScaler loadedInScaler = DataScaler.Load($@".\{model.Name}\input_{model.Name}.bin");
        DataScaler loadedOutScaler = DataScaler.Load($@".\{model.Name}\target_{model.Name}.bin");
        return (loadedInScaler, loadedOutScaler);
    }
    public static (NeuralNet model, DataScaler inScaler, DataScaler outScaler) Load(string modelName)
    {
        NeuralNet loadedModel = NeuralNet.Load($@".\{modelName}\{modelName}.nn");
        DataScaler loadedInScaler = DataScaler.Load($@".\{modelName}\input_{modelName}.bin");
        DataScaler loadedOutScaler = DataScaler.Load($@".\{modelName}\target_{modelName}.bin");
        return (loadedModel, loadedInScaler, loadedOutScaler);
    }
    private static (Dataset trainData, Dataset testData) LoadDataset(string filePath, int inputColumnsCount, int outputColumnsCount, int shiftOutput = 0)
    {
        Dataset allData;

        using (ConsoleProgressBar loadProgress = new("Чтение датасета"))
        {
            allData = ExcelDataLoader.LoadFromCsv(
                filePath: filePath,
                inputColumnsCount: inputColumnsCount,
                outputColumnsCount: outputColumnsCount,
                shiftOutput: shiftOutput,
                onProgress: (cur, tot) => loadProgress.Report(cur, tot));
        }

        (Dataset trainData,Dataset testData) = allData.ShuffleAndSplit(testRatio: 0.2, seed: 42);
        Message.Normal($"Загружено примеров: всего={allData.SampleCount}, train={trainData.SampleCount}, test={testData.SampleCount}");
        return (trainData, trainData);
    }
    public static double[] Run(double[] input, NeuralNet model, DataScaler inScaler, DataScaler outScaler)
    {
        double[][] normInputs = inScaler.Transform([input]);
        double[][] normPreds =  CalculateTests(model, normInputs);
        return outScaler.InverseTransform(normPreds[0]);
    }
    public static double[] Run(double[] input, string modelName)
    {
        (NeuralNet model, DataScaler inScaler, DataScaler outScaler) = Load(modelName);
        double[][] normInputs = inScaler.Transform([input]);
        double[][] normPreds =  CalculateTests(model, normInputs);
        return outScaler.InverseTransform(normPreds[0]);
    }
    private static void Test(Dataset dataset, NeuralNet model, string[] inputNames,  string[] outputNames, int previewCount = 5 )
    {
        (DataScaler inScaler, DataScaler outScaler) = Load(model);
        double[][] normInputs = inScaler.Transform(dataset.Inputs);
        double[][] normPreds = CalculateTests(model, normInputs);

        PreviewTests(dataset.Targets, outScaler, dataset.Inputs.Length, normPreds, previewCount);
        SaveTest(dataset.Inputs, dataset.Targets, normPreds, outScaler, model.Name, inputNames, outputNames);
    }
    private static void SaveTest(double[][] inputs, double[][] targets, double[][] normPreds, DataScaler loadedOutScaler, string modelName, string[] inputNames, string[] outputNames)
    {
        double[][] realPreds = new double[normPreds.Length][];
        for (int i = 0; i < normPreds.Length; i++)
            realPreds[i] = loadedOutScaler.InverseTransform(normPreds[i]);

        string reportPath = $@".\{modelName}\{modelName}_test_report.csv";
        using (ConsoleProgressBar exportProgress = new("Экспорт отчёта CSV"))
        {
            TestReportExporter.ExportToCsv(
                filePath: reportPath,
                inputs: inputs,
                actualTargets: targets,
                predictedTargets: realPreds,
                delimiter: ';',
                inputNames: inputNames,
                outputNames: outputNames,
                onProgress: (cur, tot) => exportProgress.Report(cur, tot));
        }

        Message.Normal($"Подробный отчёт сохранён в файл: {reportPath}");
    }
    private static void PreviewTests(double[][] targets, DataScaler? loadedOutScaler, int sampleCount, double[][] normPreds, int previewCount)
    {
        int outputCount = targets[0].Length;
        double[] sumAbsError = new double[outputCount];
        double[] sumSqError = new double[outputCount];
        double[] maxAbsError = new double[outputCount];
        double[] sumRelErrorPct = new double[outputCount];
        int[] validRelCount = new int[outputCount];
        previewCount = Math.Min(5, sampleCount);
        Message.Log($"\n--- Примеры прогнозов (первые {previewCount} из {sampleCount}) ---");

        for (int i = 0; i < sampleCount; i++)
        {
            double[] realPred = loadedOutScaler == null ? normPreds[i] : loadedOutScaler.InverseTransform(normPreds[i]);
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
                Message.Log($"[{i}] Прогноз: [{FormatVector(realPred)}] | Эталон: [{FormatVector(actual)}]");
            }
        }

        Message.Log($"\n--- Итоговые метрики качества на тестовой выборке ({sampleCount} примеров) ---");
        double totalMse = 0.0;
        double totalMae = 0.0;

        for (int j = 0; j < outputCount; j++)
        {
            double mae = sumAbsError[j] / sampleCount;
            double rmse = Math.Sqrt(sumSqError[j] / sampleCount);
            double mape = validRelCount[j] > 0 ? sumRelErrorPct[j] / validRelCount[j] : 0.0;

            totalMse += sumSqError[j] / sampleCount;
            totalMae += mae;

            Message.Log($"Выход #{j + 1}: MAE = {mae:F4} | RMSE = {rmse:F4} | MaxErr = {maxAbsError[j]:F4} | MAPE = {mape:F2}%");
        }

        Message.Log($"Общий средний MAE: {(totalMae / outputCount):F4} | Общий MSE: {(totalMse / outputCount):F4}");
    }
    private static double[][] CalculateTests(NeuralNet model, double[][] normInputs)
    {
        using ConsoleProgressBar predictProgress = new("Расчёт прогнозов");
        double[][] normPreds = model.PredictBatch(
            normInputs,
            onProgress: (current, total) => predictProgress.Report(current, total, showEta: true));

        return normPreds;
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
    private static  (double[][] scaledInputs, double[][] scaledTargets) GetDataScalers(double[][] inputs, double[][] targets, NeuralNet model, ScalingMode inputMode = ScalingMode.MinMaxMinusOneToOne, ScalingMode outputMode = ScalingMode.MinMaxZeroToOne)
    {
        int countInput = inputs[0].Length;
        int countOutput = targets[0].Length;
        DataScaler inputScaler = new(featureCount: countInput, inputMode);
        DataScaler targetScaler = new(featureCount: countOutput, outputMode);

        double[][] scaledInputs = inputScaler.FitTransform(inputs);
        double[][] scaledTargets = targetScaler.FitTransform(targets);
        inputScaler.Save($@".\{model.Name}\input_{model.Name}.bin");
        targetScaler.Save($@".\{model.Name}\target_{model.Name}.bin");
        return (scaledInputs, scaledTargets);
    }
    private static void Train(double[][] scaledInputs, double[][] scaledTargets, NeuralNet model, int totalEpochs, int batchSize, double learningRate, double minLearningRate, OptimizerType optimizerType = OptimizerType.Adam)
    {
        ModelCheckpoint checkpoint = new(model);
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
                    // ReSharper disable once AccessToDisposedClosure
                    trainProgress.ReportTrainingStep(epoch, epochs, batch, totalBatches, batchLoss, checkpoint.BestLoss);
                },
                onEpochEnd: (epoch, loss) =>
                {
                    checkpoint.OnEpochEnd(epoch, loss);
                },
                shuffleEachEpoch: true,
                optimizer: optimizerType,
                seed: 42,
                minLearningRate: minLearningRate);
        }

        Message.Normal($"Чекпоинт: лучшая модель сохранена на эпохе {checkpoint.BestEpoch} (Best Loss = {checkpoint.BestLoss:F6}, сохранений: {checkpoint.SaveCount}).");
    }
}