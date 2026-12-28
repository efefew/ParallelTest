using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace Excel
{
    public sealed class Dataset(double[][] inputs, double[][] targets, int inputCount, int outputCount)
    {
        public double[][] Inputs { get; } = inputs ?? throw new ArgumentNullException(nameof(inputs));
        public double[][] Targets { get; } = targets ?? throw new ArgumentNullException(nameof(targets));
        public int SampleCount => Inputs.Length;
        public int InputCount { get; } = inputCount;
        public int OutputCount { get; } = outputCount;

        /// <summary>
        /// Детерминированно перемешивает выборку алгоритмом Фишера — Йетса (сохраняя соответствие Inputs[i] и Targets[i])
        /// и делит её на обучающую и тестовую части.
        /// </summary>
        public (Dataset Train, Dataset Test) ShuffleAndSplit(double testRatio = 0.2, int seed = 42)
        {
            if (testRatio is <= 0.0 or >= 1.0)
                throw new ArgumentOutOfRangeException(nameof(testRatio), "Доля тестовой выборки должна быть строго между 0 и 1.");

            int total = SampleCount;
            if (total < 2)
                throw new InvalidOperationException("Для разделения на train и test необходимо минимум 2 примера.");

            int testCount = Math.Max(1, Math.Min(total - 1, (int)Math.Round(total * testRatio)));
            int trainCount = total - testCount;

            int[] indices = new int[total];
            for (int i = 0; i < total; i++)
                indices[i] = i;

            Random rng = new(seed);
            for (int i = total - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (indices[i], indices[j]) = (indices[j], indices[i]);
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
                new Dataset(trainInputs, trainTargets, InputCount, OutputCount),
                new Dataset(testInputs, testTargets, InputCount, OutputCount)
            );
        }
    }

    public static class ExcelData
    {
        private static readonly DateTime EXCEL_EPOCH1900 = new(1899, 12, 30);
        private static readonly CultureInfo RU_CULTURE = CultureInfo.GetCultureInfo("ru-RU");
        public static void SaveDatasetToCsv(
    Dataset dataset,
    string filePath,
    string[] headers,
    Action<int, int>? onProgress = null)
        {
            int total = dataset.Inputs.Length;
            if (!filePath.Contains(".csv"))
            {
                filePath += ".csv";
            }

            using StreamWriter writer = new(filePath, false, Encoding.UTF8, bufferSize: 65536);

            // 1. Записываем шапку
            writer.WriteLine(string.Join(';', headers));

            // 2. Построчно записываем входы и выходы с точкой как разделителем дробной части
            Span<char> numBuffer = stackalloc char[32];
            StringBuilder lineBuilder = new(256);

            for (int i = 0; i < total; i++)
            {
                lineBuilder.Clear();
                double[] inp = dataset.Inputs[i];
                double[] outp = dataset.Targets[i];

                for (int j = 0; j < inp.Length; j++)
                {
                    if (j > 0) lineBuilder.Append(';');
                    inp[j].TryFormat(numBuffer, out int written, "G15", CultureInfo.InvariantCulture);
                    lineBuilder.Append(numBuffer[..written]);
                }

                for (int j = 0; j < outp.Length; j++)
                {
                    lineBuilder.Append(';');
                    outp[j].TryFormat(numBuffer, out int written, "G15", CultureInfo.InvariantCulture);
                    lineBuilder.Append(numBuffer[..written]);
                }

                writer.WriteLine(lineBuilder);

                if (onProgress != null && (((i + 1) & 0x3FF) == 0 || i + 1 == total))
                    onProgress(i + 1, total);
            }
        }
        /// <summary>
        /// Загружает обучающую выборку из файла Excel (.xlsx) с отображением прогресса.
        /// Автоматически восстанавливает дробные числа, которые Excel ошибочно преобразовал в даты.
        /// </summary>
        public static Dataset LoadDataset(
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

            using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 131072);
            using XLWorkbook workbook = new(stream);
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
            List<double[]> inputsList = new((int)Math.Min(int.MaxValue, totalRowsToProcess));
            List<double[]> targetsList = new((int)Math.Min(int.MaxValue, totalRowsToProcess));

            long processedRows = 0;
            for (int row = firstTargetExcelRow; row <= lastTargetExcelRow; row++)
            {
                processedRows++;
                onProgress?.Invoke(processedRows, totalRowsToProcess);

                if (IsRowEmpty(worksheet, row, startColumn, totalColumns))
                    continue;

                double[] inputRow = new double[inputColumnsCount];
                List<double> outputRow = new(outputColumnsCount);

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

            return new Dataset(
                inputsList.ToArray(),
                targetsList.ToArray(),
                inputColumnsCount,
                actualOutputCount);
        }

        private sealed class CsvLineBatch(string[] lines, int[] physicalLineNumbers, int count, long bytesAfterBatch)
        {
            public readonly string[] LINES = lines;
            public readonly int[] PHYSICAL_LINE_NUMBERS = physicalLineNumbers;
            public readonly int COUNT = count;
            public readonly long BYTES_AFTER_BATCH = bytesAfterBatch;
            public double[][] Inputs;
            public double[][] Targets;
        }

        /// <summary>
        /// Многопоточная высокоскоростная загрузка выборки напрямую из CSV-файла MATLAB.
        /// Читает строки крупными батчами и параллельно парсит их по всем ядрам CPU без лишних аллокаций.
        /// </summary>
        public static Dataset LoadFromCsv(
            string filePath,
            int inputColumnsCount,
            int outputColumnsCount,
            int shiftOutput = 0,
            int startRow = 0,
            int? endRow = null,
            bool hasHeader = true,
            char delimiter = ';',
            Action<long, long>? onProgress = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Путь к файлу не может быть пустым.", nameof(filePath));
            if (inputColumnsCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(inputColumnsCount), "Количество входных столбцов должно быть больше 0.");
            if (outputColumnsCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(outputColumnsCount), "Количество выходных столбцов должно быть больше 0.");
            if (shiftOutput < 0)
                throw new ArgumentOutOfRangeException(nameof(shiftOutput), "Сдвиг выходных столбцов не может быть отрицательным.");
            if (startRow < 0)
                throw new ArgumentOutOfRangeException(nameof(startRow), "Начальная строка должна быть >= 0.");
            if (endRow.HasValue && endRow.Value < startRow)
                throw new ArgumentOutOfRangeException(nameof(endRow), "Конечная строка не может быть меньше начальной.");
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"CSV-файл не найден: {filePath}", filePath);

            int outputStartColumn = inputColumnsCount + shiftOutput;
            int totalExpectedColumns = outputStartColumn + outputColumnsCount;
            long totalBytes = new FileInfo(filePath).Length;

            int estimatedRows = endRow.HasValue
                ? Math.Max(16, endRow.Value - startRow + 1)
                : (int)Math.Min(10_000_000L, Math.Max(1024L, totalBytes / 70L));

            List<double[]> inputsList = new(estimatedRows);
            List<double[]> targetsList = new(estimatedRows);

            const int BATCH_SIZE = 16384;
            int maxInFlightBatches = Math.Max(2, Environment.ProcessorCount * 2);

            Queue<Task<CsvLineBatch>> inFlight = new(maxInFlightBatches);
            int actualOutputCount = -1;

            void DrainCompletedBatch(Task<CsvLineBatch> completedTask)
            {
                CsvLineBatch parsed = completedTask.GetAwaiter().GetResult();
                for (int i = 0; i < parsed.COUNT; i++)
                {
                    double[] targetRow = parsed.Targets[i];
                    if (actualOutputCount < 0)
                    {
                        actualOutputCount = targetRow.Length;
                    }
                    else if (targetRow.Length != actualOutputCount)
                    {
                        throw new InvalidDataException(
                            $"Строка {parsed.PHYSICAL_LINE_NUMBERS[i]}: длина выходного вектора ({targetRow.Length}) отличается от первой загруженной записи ({actualOutputCount}).");
                    }

                    inputsList.Add(parsed.Inputs[i]);
                    targetsList.Add(targetRow);
                }

                onProgress?.Invoke(parsed.BYTES_AFTER_BATCH, totalBytes);
            }

            using (FileStream fs = new(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 524288,
                options: FileOptions.SequentialScan))
            using (StreamReader reader = new(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 524288))
            {
                int physicalLineNumber = 0;
                int dataRowIndex = -1;

                string[] batchLines = new string[BATCH_SIZE];
                int[] batchLineNums = new int[BATCH_SIZE];
                int batchCount = 0;

                while (reader.ReadLine() is { } line)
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

                    if (batchCount == BATCH_SIZE)
                    {
                        CsvLineBatch batch = new(batchLines, batchLineNums, batchCount, fs.Position);
                        inFlight.Enqueue(Task.Run(() => ParseBatchWorker(batch, delimiter, inputColumnsCount, outputStartColumn, outputColumnsCount, totalExpectedColumns)));

                        if (inFlight.Count >= maxInFlightBatches)
                        {
                            DrainCompletedBatch(inFlight.Dequeue());
                        }

                        batchLines = new string[BATCH_SIZE];
                        batchLineNums = new int[BATCH_SIZE];
                        batchCount = 0;
                    }
                }

                if (batchCount > 0)
                {
                    CsvLineBatch lastBatch = new(batchLines, batchLineNums, batchCount, fs.Position);
                    inFlight.Enqueue(Task.Run(() => ParseBatchWorker(lastBatch, delimiter, inputColumnsCount, outputStartColumn, outputColumnsCount, totalExpectedColumns)));
                }

                while (inFlight.Count > 0)
                {
                    DrainCompletedBatch(inFlight.Dequeue());
                }

                onProgress?.Invoke(totalBytes, totalBytes);
            }

            if (inputsList.Count == 0)
                throw new InvalidDataException("CSV-файл не содержит строк с данными в указанном диапазоне.");

            return new Dataset(
                inputsList.ToArray(),
                targetsList.ToArray(),
                inputColumnsCount,
                targetsList[0].Length);
        }

        private static CsvLineBatch ParseBatchWorker(
            CsvLineBatch batch,
            char delimiter,
            int inputColumnsCount,
            int outputStartColumn,
            int outputColumnsCount,
            int totalExpectedColumns)
        {
            int count = batch.COUNT;
            double[][] inputs = new double[count][];
            double[][] targets = new double[count][];
            List<double> outputBuffer = new(outputColumnsCount * 4);

            for (int i = 0; i < count; i++)
            {
                double[] inputRow = new double[inputColumnsCount];
                outputBuffer.Clear();

                ParseCsvLineSpan(
                    batch.LINES[i].AsSpan(),
                    delimiter,
                    inputColumnsCount,
                    outputStartColumn,
                    totalExpectedColumns,
                    batch.PHYSICAL_LINE_NUMBERS[i],
                    inputRow,
                    outputBuffer);

                inputs[i] = inputRow;
                targets[i] = outputBuffer.ToArray();

                // Освобождаем ссылку на исходную строку, чтобы GC мог сразу собирать память
                batch.LINES[i] = null;
            }

            batch.Inputs = inputs;
            batch.Targets = targets;
            return batch;
        }

        private static void ParseCsvLineSpan(
            ReadOnlySpan<char> line,
            char delimiter,
            int inputColumnsCount,
            int outputStartColumn,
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

                if (colIndex < inputColumnsCount)
                {
                    ReadOnlySpan<char> fieldSpan = line.Slice(fieldStart, fieldEnd - fieldStart);
                    if (!TryParseFlexibleDoubleSpan(fieldSpan, out double val))
                        throw new FormatException($"Строка {physicalLineNumber}, столбец {colIndex + 1}: не удалось распознать число '{fieldSpan.ToString()}'.");
                    inputRow[colIndex] = val;
                }
                else if (colIndex >= outputStartColumn)
                {
                    ReadOnlySpan<char> fieldSpan = line.Slice(fieldStart, fieldEnd - fieldStart);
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
                while (i < n && (cleaned[i] == ' ' || cleaned[i] == '	'))
                    i++;

                if (i >= n)
                    break;

                int tokenStart = i;
                while (i < n && cleaned[i] != ' ' && cleaned[i] != '	')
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

            if (double.TryParse(cleaned, NumberStyles.Float | NumberStyles.AllowThousands, RU_CULTURE, out result))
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

            if (cell.DataType is XLDataType.DateTime or XLDataType.Number)
            {
                targetBuffer.Add(ReadCellAsDouble(cell, row, col));
                return;
            }

            string rawText = cell.GetString().Trim();
            ParseVectorOrScalarSpan(rawText.AsSpan(), row, col, targetBuffer);
        }

        private static double RecoverNumberFromCorruptedDate(DateTime dt, string? numberFormat)
        {
            string fmt = (numberFormat ?? string.Empty).ToLowerInvariant();
            bool hasDay = fmt.Contains('d');
            bool hasMonth = fmt.Contains('m');
            bool hasYear = fmt.Contains('y');

            if (!hasDay && hasMonth && hasYear)
            {
                int yearTwoDigits = dt.Year % 100;
                int integerPart = dt is { Month: 6, Day: 1 } ? 0 : dt.Month;
                string reconstructed = $"{integerPart}.{yearTwoDigits:D2}";
                if (double.TryParse(reconstructed, NumberStyles.Float, CultureInfo.InvariantCulture, out double valMy))
                    return valMy;
            }

            string dayMonthStr = $"{dt.Day}.{dt.Month}";
            if (double.TryParse(dayMonthStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double valDm))
                return valDm;

            return (dt - EXCEL_EPOCH1900).TotalDays;
        }
    }
}
