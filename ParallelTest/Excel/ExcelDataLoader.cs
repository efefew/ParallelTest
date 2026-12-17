using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;

namespace Excel
{
    public sealed class DatasetLoadResult
    {
        public double[][] Inputs { get; }
        public double[][] Targets { get; }
        public int SampleCount => Inputs.Length;
        public int InputCount { get; }
        public int OutputCount { get; }

        public DatasetLoadResult(double[][] inputs, double[][] targets, int inputCount, int outputCount)
        {
            Inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
            Targets = targets ?? throw new ArgumentNullException(nameof(targets));
            InputCount = inputCount;
            OutputCount = outputCount;
        }

        /// <summary>
        /// Детерминированно перемешивает выборку алгоритмом Фишера — Йетса (сохраняя соответствие Inputs[i] и Targets[i])
        /// и делит её на обучающую и тестовую части.
        /// </summary>
        public (DatasetLoadResult Train, DatasetLoadResult Test) ShuffleAndSplit(double testRatio = 0.2, int seed = 42)
        {
            if (testRatio <= 0.0 || testRatio >= 1.0)
                throw new ArgumentOutOfRangeException(nameof(testRatio), "Доля тестовой выборки должна быть строго между 0 и 1.");

            int total = SampleCount;
            if (total < 2)
                throw new InvalidOperationException("Для разделения на train и test необходимо минимум 2 примера.");

            int testCount = Math.Max(1, Math.Min(total - 1, (int)Math.Round(total * testRatio)));
            int trainCount = total - testCount;

            int[] indices = new int[total];
            for (int i = 0; i < total; i++)
                indices[i] = i;

            Random rng = new Random(seed);
            for (int i = total - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                int temp = indices[i];
                indices[i] = indices[j];
                indices[j] = temp;
            }

            double[][] trainInputs = new double[trainCount][];
            double[][] trainTargets = new double[trainCount][];
            for (int i = 0; i < trainCount; i++)
            {
                int srcIdx = indices[i];
                trainInputs[i] = Inputs[srcIdx];
                trainTargets[i] = Targets[srcIdx];
            }

            double[][] testInputs = new double[testCount][];
            double[][] testTargets = new double[testCount][];
            for (int i = 0; i < testCount; i++)
            {
                int srcIdx = indices[trainCount + i];
                testInputs[i] = Inputs[srcIdx];
                testTargets[i] = Targets[srcIdx];
            }

            return (
                new DatasetLoadResult(trainInputs, trainTargets, InputCount, OutputCount),
                new DatasetLoadResult(testInputs, testTargets, InputCount, OutputCount)
            );
        }
    }

    public static class ExcelDataLoader
    {
        private static readonly DateTime ExcelEpoch1900 = new DateTime(1899, 12, 30);
        private static readonly CultureInfo RuCulture = CultureInfo.GetCultureInfo("ru-RU");

        /// <summary>
        /// Загружает обучающую выборку из файла Excel (.xlsx) с отображением прогресса.
        /// Автоматически восстанавливает дробные числа, которые Excel ошибочно преобразовал в даты.
        /// </summary>
        public static DatasetLoadResult LoadDataset(
            string filePath,
            int inputColumnsCount,
            int outputColumnsCount,
            int startRow = 0,
            int? endRow = null,
            bool hasHeader = true,
            int startColumn = 1,
            int worksheetIndex = 1,
            Action<long, long> onProgress = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Путь к файлу не может быть пустым.", nameof(filePath));
            if (inputColumnsCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(inputColumnsCount), "Количество входных столбцов должно быть больше 0.");
            if (outputColumnsCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(outputColumnsCount), "Количество выходных столбцов должно быть больше 0.");
            if (startRow < 0)
                throw new ArgumentOutOfRangeException(nameof(startRow), "Начальная строка должна быть >= 0.");
            if (endRow.HasValue && endRow.Value < startRow)
                throw new ArgumentOutOfRangeException(nameof(endRow), "Конечная строка не может быть меньше начальной.");
            if (startColumn < 1)
                throw new ArgumentOutOfRangeException(nameof(startColumn), "Начальный столбец должен быть >= 1.");
            if (worksheetIndex < 1)
                throw new ArgumentOutOfRangeException(nameof(worksheetIndex), "Номер листа должен быть >= 1.");

            if (!File.Exists(filePath))
                throw new FileNotFoundException($"Файл Excel не найден: {filePath}", filePath);

            using (FileStream stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 131072))
            using (XLWorkbook workbook = new XLWorkbook(stream))
            {
                if (worksheetIndex > workbook.Worksheets.Count)
                    throw new ArgumentOutOfRangeException(nameof(worksheetIndex), $"В книге всего листов: {workbook.Worksheets.Count}.");

                IXLWorksheet worksheet = workbook.Worksheet(worksheetIndex);
                IXLRange usedRange = worksheet.RangeUsed();
                if (usedRange == null)
                    throw new InvalidDataException("Выбранный лист Excel пуст.");

                int firstDataExcelRow = hasHeader ? 2 : 1;
                int lastExcelRow = usedRange.LastRow().RowNumber();
                int totalColumns = inputColumnsCount + outputColumnsCount;

                int firstTargetExcelRow = firstDataExcelRow + startRow;
                int lastTargetExcelRow = endRow.HasValue
                    ? Math.Min(lastExcelRow, firstDataExcelRow + endRow.Value)
                    : lastExcelRow;

                long totalRowsToProcess = Math.Max(0, lastTargetExcelRow - firstTargetExcelRow + 1);
                List<double[]> inputsList = new List<double[]>((int)Math.Min(int.MaxValue, totalRowsToProcess));
                List<double[]> targetsList = new List<double[]>((int)Math.Min(int.MaxValue, totalRowsToProcess));

                long processedRows = 0;
                for (int row = firstTargetExcelRow; row <= lastTargetExcelRow; row++)
                {
                    processedRows++;
                    onProgress?.Invoke(processedRows, totalRowsToProcess);

                    if (IsRowEmpty(worksheet, row, startColumn, totalColumns))
                        continue;

                    double[] inputRow = new double[inputColumnsCount];
                    List<double> outputRow = new List<double>(outputColumnsCount);

                    for (int i = 0; i < inputColumnsCount; i++)
                    {
                        int col = startColumn + i;
                        inputRow[i] = ReadCellAsDouble(worksheet.Cell(row, col), row, col);
                    }

                    for (int j = 0; j < outputColumnsCount; j++)
                    {
                        int col = startColumn + inputColumnsCount + j;
                        ReadCellAsDoubleArray(worksheet.Cell(row, col), row, col, outputRow);
                    }

                    inputsList.Add(inputRow);
                    targetsList.Add(outputRow.ToArray());
                }

                if (inputsList.Count == 0)
                    throw new InvalidDataException("В указанном диапазоне не найдено ни одной непустой строки с данными.");

                int actualOutputCount = targetsList[0].Length;
                for (int r = 1; r < targetsList.Count; r++)
                {
                    if (targetsList[r].Length != actualOutputCount)
                        throw new InvalidDataException($"Несовпадение длины выходного вектора в строке {firstTargetExcelRow + r}: ожидалось {actualOutputCount}, получено {targetsList[r].Length}.");
                }

                return new DatasetLoadResult(
                    inputsList.ToArray(),
                    targetsList.ToArray(),
                    inputColumnsCount,
                    actualOutputCount);
            }
        }

        private sealed class CsvLineBatch
        {
            public readonly string[] Lines;
            public readonly int[] PhysicalLineNumbers;
            public readonly int Count;
            public readonly long BytesAfterBatch;
            public double[][] Inputs;
            public double[][] Targets;

            public CsvLineBatch(string[] lines, int[] physicalLineNumbers, int count, long bytesAfterBatch)
            {
                Lines = lines;
                PhysicalLineNumbers = physicalLineNumbers;
                Count = count;
                BytesAfterBatch = bytesAfterBatch;
            }
        }

        /// <summary>
        /// Многопоточная высокоскоростная загрузка выборки напрямую из CSV-файла MATLAB.
        /// Читает строки крупными батчами и параллельно парсит их по всем ядрам CPU без лишних аллокаций.
        /// </summary>
        public static DatasetLoadResult LoadFromCsv(
            string filePath,
            int inputColumnsCount,
            int outputColumnsCount,
            int startRow = 0,
            int? endRow = null,
            bool hasHeader = true,
            char delimiter = ';',
            Action<long, long> onProgress = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Путь к файлу не может быть пустым.", nameof(filePath));
            if (inputColumnsCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(inputColumnsCount), "Количество входных столбцов должно быть больше 0.");
            if (outputColumnsCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(outputColumnsCount), "Количество выходных столбцов должно быть больше 0.");
            if (startRow < 0)
                throw new ArgumentOutOfRangeException(nameof(startRow), "Начальная строка должна быть >= 0.");
            if (endRow.HasValue && endRow.Value < startRow)
                throw new ArgumentOutOfRangeException(nameof(endRow), "Конечная строка не может быть меньше начальной.");
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"CSV-файл не найден: {filePath}", filePath);

            int totalExpectedColumns = inputColumnsCount + outputColumnsCount;
            long totalBytes = new FileInfo(filePath).Length;

            int estimatedRows = endRow.HasValue
                ? Math.Max(16, endRow.Value - startRow + 1)
                : (int)Math.Min(10_000_000L, Math.Max(1024L, totalBytes / 70L));

            List<double[]> inputsList = new List<double[]>(estimatedRows);
            List<double[]> targetsList = new List<double[]>(estimatedRows);

            const int batchSize = 16384;
            int maxInFlightBatches = Math.Max(2, Environment.ProcessorCount * 2);

            Queue<Task<CsvLineBatch>> inFlight = new Queue<Task<CsvLineBatch>>(maxInFlightBatches);
            int actualOutputCount = -1;

            void DrainCompletedBatch(Task<CsvLineBatch> completedTask)
            {
                CsvLineBatch parsed = completedTask.GetAwaiter().GetResult();
                for (int i = 0; i < parsed.Count; i++)
                {
                    double[] targetRow = parsed.Targets[i];
                    if (actualOutputCount < 0)
                    {
                        actualOutputCount = targetRow.Length;
                    }
                    else if (targetRow.Length != actualOutputCount)
                    {
                        throw new InvalidDataException(
                            $"Строка {parsed.PhysicalLineNumbers[i]}: длина выходного вектора ({targetRow.Length}) отличается от первой загруженной записи ({actualOutputCount}).");
                    }

                    inputsList.Add(parsed.Inputs[i]);
                    targetsList.Add(targetRow);
                }

                onProgress?.Invoke(parsed.BytesAfterBatch, totalBytes);
            }

            using (FileStream fs = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 524288,
                options: FileOptions.SequentialScan))
            using (StreamReader reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 524288))
            {
                int physicalLineNumber = 0;
                int dataRowIndex = -1;

                string[] batchLines = new string[batchSize];
                int[] batchLineNums = new int[batchSize];
                int batchCount = 0;

                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    physicalLineNumber++;

                    if (physicalLineNumber == 1 && hasHeader)
                        continue;

                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    dataRowIndex++;

                    if (dataRowIndex < startRow)
                        continue;

                    if (endRow.HasValue && dataRowIndex > endRow.Value)
                        break;

                    batchLines[batchCount] = line;
                    batchLineNums[batchCount] = physicalLineNumber;
                    batchCount++;

                    if (batchCount == batchSize)
                    {
                        CsvLineBatch batch = new CsvLineBatch(batchLines, batchLineNums, batchCount, fs.Position);
                        inFlight.Enqueue(Task.Run(() => ParseBatchWorker(batch, delimiter, inputColumnsCount, outputColumnsCount, totalExpectedColumns)));

                        if (inFlight.Count >= maxInFlightBatches)
                        {
                            DrainCompletedBatch(inFlight.Dequeue());
                        }

                        batchLines = new string[batchSize];
                        batchLineNums = new int[batchSize];
                        batchCount = 0;
                    }
                }

                if (batchCount > 0)
                {
                    CsvLineBatch lastBatch = new CsvLineBatch(batchLines, batchLineNums, batchCount, fs.Position);
                    inFlight.Enqueue(Task.Run(() => ParseBatchWorker(lastBatch, delimiter, inputColumnsCount, outputColumnsCount, totalExpectedColumns)));
                }

                while (inFlight.Count > 0)
                {
                    DrainCompletedBatch(inFlight.Dequeue());
                }

                onProgress?.Invoke(totalBytes, totalBytes);
            }

            if (inputsList.Count == 0)
                throw new InvalidDataException("CSV-файл не содержит строк с данными в указанном диапазоне.");

            return new DatasetLoadResult(
                inputsList.ToArray(),
                targetsList.ToArray(),
                inputColumnsCount,
                targetsList[0].Length);
        }

        private static CsvLineBatch ParseBatchWorker(
            CsvLineBatch batch,
            char delimiter,
            int inputColumnsCount,
            int outputColumnsCount,
            int totalExpectedColumns)
        {
            int count = batch.Count;
            double[][] inputs = new double[count][];
            double[][] targets = new double[count][];
            List<double> outputBuffer = new List<double>(outputColumnsCount * 4);

            for (int i = 0; i < count; i++)
            {
                double[] inputRow = new double[inputColumnsCount];
                outputBuffer.Clear();

                ParseCsvLineSpan(
                    batch.Lines[i].AsSpan(),
                    delimiter,
                    inputColumnsCount,
                    outputColumnsCount,
                    totalExpectedColumns,
                    batch.PhysicalLineNumbers[i],
                    inputRow,
                    outputBuffer);

                inputs[i] = inputRow;
                targets[i] = outputBuffer.ToArray();

                // Освобождаем ссылку на исходную строку, чтобы GC мог сразу собирать память
                batch.Lines[i] = null;
            }

            batch.Inputs = inputs;
            batch.Targets = targets;
            return batch;
        }

        private static void ParseCsvLineSpan(
            ReadOnlySpan<char> line,
            char delimiter,
            int inputColumnsCount,
            int outputColumnsCount,
            int totalExpectedColumns,
            int physicalLineNumber,
            double[] inputRow,
            List<double> outputBuffer)
        {
            int pos = 0;
            int len = line.Length;
            int colIndex = 0;

            while (pos <= len && colIndex < totalExpectedColumns)
            {
                int fieldStart = pos;
                bool inQuotes = false;

                while (pos < len)
                {
                    char c = line[pos];
                    if (c == '"')
                    {
                        if (inQuotes && pos + 1 < len && line[pos + 1] == '"')
                        {
                            pos += 2;
                            continue;
                        }
                        inQuotes = !inQuotes;
                    }
                    else if (c == delimiter && !inQuotes)
                    {
                        break;
                    }
                    pos++;
                }

                int fieldEnd = pos;
                pos++;

                ReadOnlySpan<char> fieldSpan = line.Slice(fieldStart, fieldEnd - fieldStart);

                if (colIndex < inputColumnsCount)
                {
                    if (!TryParseFlexibleDoubleSpan(fieldSpan, out double val))
                        throw new FormatException($"Строка {physicalLineNumber}, столбец {colIndex + 1}: не удалось распознать число '{fieldSpan.ToString()}'.");
                    inputRow[colIndex] = val;
                }
                else
                {
                    ParseVectorOrScalarSpan(fieldSpan, physicalLineNumber, colIndex + 1, outputBuffer);
                }

                colIndex++;
            }

            if (colIndex < totalExpectedColumns)
            {
                throw new InvalidDataException(
                    $"Строка {physicalLineNumber}: ожидалось минимум {totalExpectedColumns} столбцов, найдено {colIndex}.");
            }
        }

        private static void ParseVectorOrScalarSpan(
            ReadOnlySpan<char> rawField,
            int lineNumber,
            int columnNumber,
            List<double> targetBuffer)
        {
            ReadOnlySpan<char> cleaned = TrimQuotesAndWhitespace(rawField);
            if (cleaned.IsEmpty)
                throw new InvalidDataException($"Строка {lineNumber}, столбец {columnNumber}: пустое значение.");

            if (TryParseFlexibleDoubleSpan(cleaned, out double singleVal))
            {
                targetBuffer.Add(singleVal);
                return;
            }

            int i = 0;
            int n = cleaned.Length;
            int parsedCount = 0;

            while (i < n)
            {
                while (i < n && (cleaned[i] == ' ' || cleaned[i] == '\t'))
                    i++;

                if (i >= n)
                    break;

                int tokenStart = i;
                while (i < n && cleaned[i] != ' ' && cleaned[i] != '\t')
                    i++;

                ReadOnlySpan<char> token = cleaned.Slice(tokenStart, i - tokenStart);
                if (!TryParseFlexibleDoubleSpan(token, out double elem))
                    throw new FormatException($"Строка {lineNumber}, столбец {columnNumber}: не удалось распознать элемент вектора '{token.ToString()}'.");

                targetBuffer.Add(elem);
                parsedCount++;
            }

            if (parsedCount == 0)
                throw new FormatException($"Строка {lineNumber}, столбец {columnNumber}: не удалось преобразовать '{rawField.ToString()}' в число.");
        }

        private static ReadOnlySpan<char> TrimQuotesAndWhitespace(ReadOnlySpan<char> span)
        {
            span = span.Trim();
            while (span.Length > 0 && span[0] == '"')
                span = span.Slice(1);
            while (span.Length > 0 && span[span.Length - 1] == '"')
                span = span.Slice(0, span.Length - 1);
            return span.Trim();
        }

        private static bool TryParseFlexibleDoubleSpan(ReadOnlySpan<char> span, out double result)
        {
            ReadOnlySpan<char> cleaned = TrimQuotesAndWhitespace(span);
            if (cleaned.IsEmpty)
            {
                result = 0.0;
                return false;
            }

            if (double.TryParse(cleaned, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out result))
                return true;

            if (double.TryParse(cleaned, NumberStyles.Float | NumberStyles.AllowThousands, RuCulture, out result))
                return true;

            return false;
        }

        private static bool IsRowEmpty(IXLWorksheet worksheet, int row, int startColumn, int columnCount)
        {
            for (int offset = 0; offset < columnCount; offset++)
            {
                if (!worksheet.Cell(row, startColumn + offset).IsEmpty())
                    return false;
            }
            return true;
        }

        private static double ReadCellAsDouble(IXLCell cell, int row, int col)
        {
            if (cell.IsEmpty())
                throw new InvalidDataException($"Пустая ячейка в строке {row}, столбце {col}.");

            if (cell.DataType == XLDataType.DateTime)
            {
                DateTime dt = cell.GetDateTime();
                return RecoverNumberFromCorruptedDate(dt, cell.Style.NumberFormat.Format);
            }

            if (cell.DataType == XLDataType.Number)
                return cell.GetDouble();

            string rawText = cell.GetString().Trim();
            if (TryParseFlexibleDoubleSpan(rawText.AsSpan(), out double parsed))
                return parsed;

            if (cell.TryGetValue(out double numericValue))
                return numericValue;

            throw new FormatException($"Не удалось преобразовать значение '{rawText}' в число (строка {row}, столбец {col}).");
        }

        private static void ReadCellAsDoubleArray(IXLCell cell, int row, int col, List<double> targetBuffer)
        {
            if (cell.IsEmpty())
                throw new InvalidDataException($"Пустая ячейка в строке {row}, столбце {col}.");

            if (cell.DataType == XLDataType.DateTime || cell.DataType == XLDataType.Number)
            {
                targetBuffer.Add(ReadCellAsDouble(cell, row, col));
                return;
            }

            string rawText = cell.GetString().Trim();
            ParseVectorOrScalarSpan(rawText.AsSpan(), row, col, targetBuffer);
        }

        private static double RecoverNumberFromCorruptedDate(DateTime dt, string numberFormat)
        {
            string fmt = (numberFormat ?? string.Empty).ToLowerInvariant();
            bool hasDay = fmt.Contains("d");
            bool hasMonth = fmt.Contains("m");
            bool hasYear = fmt.Contains("y");

            if (!hasDay && hasMonth && hasYear)
            {
                int yearTwoDigits = dt.Year % 100;
                int integerPart = (dt.Month == 6 && dt.Day == 1) ? 0 : dt.Month;
                string reconstructed = $"{integerPart}.{yearTwoDigits:D2}";
                if (double.TryParse(reconstructed, NumberStyles.Float, CultureInfo.InvariantCulture, out double valMY))
                    return valMY;
            }

            string dayMonthStr = $"{dt.Day}.{dt.Month}";
            if (double.TryParse(dayMonthStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double valDM))
                return valDM;

            return (dt - ExcelEpoch1900).TotalDays;
        }
    }
}
