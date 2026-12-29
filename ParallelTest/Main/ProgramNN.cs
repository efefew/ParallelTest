using Excel;
using NeuralNetwork;
using System.Globalization;

internal static partial class Program
{
    private static void Shutdown()
    {
        System.Diagnostics.Process.Start("shutdown", "/s /f /t 10");
    }
    public static (DataScaler inScaler, DataScaler outScaler) Load(NeuralNetModel model)
    {
        DataScaler loadedInScaler = DataScaler.Load($@".\{model.Name}\input_{model.Name}.bin");
        DataScaler loadedOutScaler = DataScaler.Load($@".\{model.Name}\target_{model.Name}.bin");
        return (loadedInScaler, loadedOutScaler);
    }
    public static NeuralNetModel LoadModelOnly(string modelName)
    {
        NeuralNetModel loadedModel = NeuralNetModel.Load($@".\{modelName}\{modelName}.nn");
        return loadedModel;
    }
    public static (NeuralNetModel model, DataScaler inScaler, DataScaler outScaler) Load(string modelName)
    {
        NeuralNetModel loadedModel = NeuralNetModel.Load($@".\{modelName}\{modelName}.nn");
        DataScaler loadedInScaler = DataScaler.Load($@".\{modelName}\input_{modelName}.bin");
        DataScaler loadedOutScaler = DataScaler.Load($@".\{modelName}\target_{modelName}.bin");
        return (loadedModel, loadedInScaler, loadedOutScaler);
    }
    private static (Dataset trainData, Dataset testData) LoadDataset(string filePath, int inputColumnsCount, int outputColumnsCount, int shiftOutput = 0, int startRow = 0, int? endRow = null)
    {
        Dataset allData;

        using (ConsoleProgressBar loadProgress = new("Чтение датасета"))
        {
            allData = ExcelData.LoadFromCsv(
                filePath: filePath,
                inputColumnsCount: inputColumnsCount,
                outputColumnsCount: outputColumnsCount,
                shiftOutput: shiftOutput,
                startRow: startRow,
                endRow: endRow,
                onProgress: (cur, tot) => loadProgress.Report(cur, tot));
        }

        (Dataset trainData,Dataset testData) = allData.ShuffleAndSplit(testRatio: 0.2, seed: 42);
        Message.Normal($"Загружено примеров: всего={allData.SampleCount}, train={trainData.SampleCount}, test={testData.SampleCount}");
        return (trainData, testData);
    }
    public static double[] Run(double[] input, NeuralNetModel model, DataScaler inScaler, DataScaler outScaler)
    {
        double[] normInput = inScaler.Transform(input);
        double[] normPred = model.Predict(normInput);
        return outScaler.InverseTransform(normPred);
    }
    public static double[] Run(double[] input, string modelName)
    {
        (NeuralNetModel model, DataScaler inScaler, DataScaler outScaler) = Load(modelName);
        double[] normInput = inScaler.Transform(input);
        double[] normPred = model.Predict(normInput);
        return outScaler.InverseTransform(normPred);
    }
    private static void Test(Dataset dataset, NeuralNetModel model, string[] inputNames,  string[] outputNames, int previewCount = 5, int saveCount = 1000)
    {
        (DataScaler inScaler, DataScaler outScaler) = Load(model);
        double[][] normInputs = inScaler.Transform(dataset.Inputs);
        double[][] normPreds = CalculateTests(model, normInputs);

        PreviewTests(dataset.Targets, outScaler, dataset.Inputs.Length, normPreds, previewCount);
        SaveTest(dataset.Inputs, dataset.Targets, normPreds, outScaler, model.Name, inputNames, outputNames, saveCount);
    }
    private static void SaveTest(double[][] inputs, double[][] targets, double[][] normPreds, DataScaler loadedOutScaler, string modelName, string[] inputNames, string[] outputNames, int saveCount = int.MaxValue)
    {
        double[][] realPreds = new double[normPreds.Length][];
        for (int i = 0; i < normPreds.Length; i++)
        {
            realPreds[i] = loadedOutScaler.InverseTransform(normPreds[i]);
        }

        string reportPath = $@".\{modelName}\{modelName}_test_report.csv";
        using (ConsoleProgressBar exportProgress = new("Экспорт отчёта CSV"))
        {
            TestReportExporter.ExportToCsv(
                filePath: reportPath,
                saveCount: saveCount,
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
    private static double[][] CalculateTests(NeuralNetModel model, double[][] normInputs)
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
    private static (double[][] scaledInputs, double[][] scaledTargets) GetCustomDataScalers(
        double[][] inputs,
        double[][] targets,
        NeuralNetModel model,
        int shiftOutput = 0)
    {
        int countInput = inputs[0].Length;   // 16
        int countOutput = targets[0].Length; // 2 (или 1)

        double coolerTin = 303.0;
        double heaterTin = 627.0;
        double delTij = 5.0;

        double minAllowedThout = coolerTin + delTij + 0.1;   // 308.1
        double maxAllowedTcout = heaterTin - delTij - 0.1;   // 621.9
        double minPossibleTcin = 275.0;
        double maxPossibleTcin = maxAllowedTcout - 5.0;      // 616.9
        double minAllowedThin = minAllowedThout + 1.0;       // 309.1
        double maxAllowedThin = 900.0;

        // Точные границы с учётом qh = maxQh * [0.1..1.0] и fcph = qh / (thin - thout)
        double[] inputMin =
        [
            0.2, 0.2, 0.2, 0.2,
        0.55, 250.0, 1.0, 50.0,
        minPossibleTcin, minAllowedThin, minAllowedThout,
        0.005, 0.005, minPossibleTcin + 1.0,
        0.005, 0.005
        ];

        double[] inputMax =
        [
            5.0, 5.0, 5.0, 5.0,
        0.99, 2500.0, 100.0, 350.0,
        maxPossibleTcin, maxAllowedThin, maxAllowedTcout,
        45000.0, 45000.0, maxAllowedTcout,
        45000.0, 45000.0
        ];

        // Предельные границы для [xArr, sumArr]
        // xArr (нагрузка рекуператора) <= min(maxQh, maxQc) = 45000.0
        double[] fullOutputMin = [0.0, 0.0];
        double[] fullOutputMax = [45000.0, 50_000_000.0];
        int[] fullLogIndices = [0, 1];

        double[] outputMin = new double[countOutput];
        double[] outputMax = new double[countOutput];
        List<int> activeLogIndices = new(countOutput);

        for (int i = 0; i < countOutput; i++)
        {
            int srcIdx = i + shiftOutput;
            outputMin[i] = fullOutputMin[srcIdx];
            outputMax[i] = fullOutputMax[srcIdx];
            if (fullLogIndices.Contains(srcIdx))
                activeLogIndices.Add(i);
        }

        DataScaler inputScaler = new(
            featureCount: countInput,
            mode: ScalingMode.MinMaxMinusOneToOne,
            logFeatureIndices: [11, 12, 14, 15]);
        inputScaler.SetManualBounds(inputMin, inputMax);

        DataScaler targetScaler = new(
            featureCount: countOutput,
            mode: ScalingMode.MinMaxZeroToOne,
            logFeatureIndices: [.. activeLogIndices]);
        targetScaler.SetManualBounds(outputMin, outputMax);

        inputScaler.Save($@".\{model.Name}\input_{model.Name}.bin");
        targetScaler.Save($@".\{model.Name}\target_{model.Name}.bin");

        double[][] scaledInputs = inputScaler.Transform(inputs);
        double[][] scaledTargets = targetScaler.Transform(targets);

        return (scaledInputs, scaledTargets);
    }


    private static  (double[][] scaledInputs, double[][] scaledTargets) GetDataScalers(
        double[][] inputs,
        double[][] targets,
        NeuralNetModel model,
        ScalingMode inputMode = ScalingMode.MinMaxMinusOneToOne,
        ScalingMode outputMode = ScalingMode.StandardZScore)
    {
        int countInput = inputs[0].Length;
        int countOutput = targets[0].Length;
        DataScaler inputScaler = new(featureCount: countInput, inputMode, logFeatureIndices: [11, 12, 14, 15]);
        DataScaler outputScaler = new(featureCount: countOutput, outputMode, logFeatureIndices: [0, 1]);

        double[][] scaledInputs = inputScaler.FitTransform(inputs);
        double[][] scaledOutput = outputScaler.FitTransform(targets);
        inputScaler.Save($@".\{model.Name}\input_{model.Name}.bin");
        outputScaler.Save($@".\{model.Name}\target_{model.Name}.bin");
        return (scaledInputs, scaledOutput);
    }
    private static void TryContinueTrain(NeuralNetModel model, Dataset data, int totalEpochs, int batchSize, double learningRate = 0.002, double minLearningRate = 0.00001, OptimizerType optimizerType = OptimizerType.Adam)
    {
        string modelName = model.Name;
        if (File.Exists($@".\{modelName}\{modelName}.nn"))
        {
            ContinueTrain(modelName, data, totalEpochs, batchSize, learningRate, minLearningRate, optimizerType);
        }
        else
        {
            Train(model, data, totalEpochs, batchSize, learningRate, minLearningRate, optimizerType);
        }
    }

    private static void ContinueTrain(string modelName, Dataset data, int totalEpochs, int batchSize, double learningRate = 0.002, double minLearningRate = 0.00001, OptimizerType optimizerType = OptimizerType.Adam)
    {
        NeuralNetModel model = LoadModelOnly(modelName);
        (DataScaler inScaler, DataScaler outScaler) = Load(model);
        double[][] scaledInputs = inScaler.Transform(data.Inputs);
        double[][] scaledOutput = outScaler.Transform(data.Targets);
        ModelCheckpoint checkpoint = new(model);
        using (ConsoleProgressBar trainProgress = new("Обучение модели"))
        {
            model.Fit(
                inputs: scaledInputs,
                targets: scaledOutput,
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

    private static void Train(NeuralNetModel model, Dataset data, int totalEpochs, int batchSize, double learningRate = 0.002, double minLearningRate = 0.00001, OptimizerType optimizerType = OptimizerType.Adam)
    {
        (double[][] scaledInputs, double[][] scaledTargets) = GetCustomDataScalers(data.Inputs, data.Targets, model);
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