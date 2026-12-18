using System.Globalization;
using System.Text;

namespace NeuralNetwork
{
    /// <summary>
    /// Экспорт результатов тестирования нейросети (входы, эталоны, прогнозы и ошибки) в CSV-файл.
    /// </summary>
    public static class TestReportExporter
    {
        public static void ExportToCsv(
            string filePath,
            double[][] inputs,
            double[][] actualTargets,
            double[][] predictedTargets,
            char delimiter = ';',
            string[] inputNames = null,
            string[] outputNames = null,
            Action<int, int> onProgress = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path cannot be empty.", nameof(filePath));
            if (inputs == null) throw new ArgumentNullException(nameof(inputs));
            if (actualTargets == null) throw new ArgumentNullException(nameof(actualTargets));
            if (predictedTargets == null) throw new ArgumentNullException(nameof(predictedTargets));

            int sampleCount = inputs.Length;
            if (sampleCount == 0)
                throw new ArgumentException("Dataset cannot be empty.", nameof(inputs));
            if (actualTargets.Length != sampleCount || predictedTargets.Length != sampleCount)
                throw new ArgumentException("Inputs, actualTargets and predictedTargets must have the same length.");

            int inputCount = inputs[0].Length;
            int outputCount = actualTargets[0].Length;

            string directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (FileStream fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 262144))
            using (StreamWriter writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
            {
                StringBuilder sb = new StringBuilder(1024);

                // Формирование заголовка CSV
                sb.Append("SampleIndex");
                for (int i = 0; i < inputCount; i++)
                {
                    sb.Append(delimiter);
                    sb.Append(inputNames != null && i < inputNames.Length && !string.IsNullOrWhiteSpace(inputNames[i])
                        ? inputNames[i]
                        : $"In_{i + 1}");
                }

                for (int j = 0; j < outputCount; j++)
                {
                    string outName = outputNames != null && j < outputNames.Length && !string.IsNullOrWhiteSpace(outputNames[j])
                        ? outputNames[j]
                        : $"Out_{j + 1}";

                    sb.Append(delimiter).Append($"{outName}_Actual");
                    sb.Append(delimiter).Append($"{outName}_Pred");
                    sb.Append(delimiter).Append($"{outName}_AbsError");
                    sb.Append(delimiter).Append($"{outName}_RelErrorPct");
                }

                writer.WriteLine(sb.ToString());

                // Построчная запись всех примеров
                for (int row = 0; row < sampleCount; row++)
                {
                    sb.Clear();
                    sb.Append(row);

                    double[] inRow = inputs[row];
                    double[] actRow = actualTargets[row];
                    double[] predRow = predictedTargets[row];

                    for (int i = 0; i < inputCount; i++)
                    {
                        sb.Append(delimiter);
                        sb.Append(inRow[i].ToString("G17", CultureInfo.InvariantCulture));
                    }

                    for (int j = 0; j < outputCount; j++)
                    {
                        double actual = actRow[j];
                        double pred = predRow[j];
                        double absErr = Math.Abs(pred - actual);
                        double relErrPct = Math.Abs(actual) > 1e-9
                            ? (absErr / Math.Abs(actual)) * 100.0
                            : 0.0;

                        sb.Append(delimiter).Append(actual.ToString("G17", CultureInfo.InvariantCulture));
                        sb.Append(delimiter).Append(pred.ToString("G17", CultureInfo.InvariantCulture));
                        sb.Append(delimiter).Append(absErr.ToString("G17", CultureInfo.InvariantCulture));
                        sb.Append(delimiter).Append(relErrPct.ToString("F4", CultureInfo.InvariantCulture));
                    }

                    writer.WriteLine(sb.ToString());

                    if (onProgress != null && (((row + 1) & 0x3FF) == 0 || row + 1 == sampleCount))
                    {
                        onProgress(row + 1, sampleCount);
                    }
                }
            }
        }
    }
}
