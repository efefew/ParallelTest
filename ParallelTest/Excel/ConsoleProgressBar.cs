using System;
using System.Diagnostics;
using System.Globalization;

namespace Excel
{
    /// <summary>
    /// Консольный прогресс-бар с отображением шагов внутри эпохи, защитой от переноса строк и расчётом ETA.
    /// </summary>
    public sealed class ConsoleProgressBar : IDisposable
    {
        private readonly string _title;
        private readonly int _barWidth;
        private readonly Stopwatch _stopwatch;
        private long _lastRenderTickMs;
        private int _lastLength;
        private bool _completed;
        private bool _hasRenderedOnce;
        private readonly bool _canPositionCursor;

        public ConsoleProgressBar(string title = "Выполнение", int barWidth = 22)
        {
            _title = title;
            _barWidth = Math.Max(10, barWidth);
            _stopwatch = Stopwatch.StartNew();
            _lastRenderTickMs = -10000;

            try
            {
                _canPositionCursor = !Console.IsOutputRedirected;
                if (_canPositionCursor)
                    Console.CursorVisible = false;
            }
            catch
            {
                _canPositionCursor = false;
            }

            Report(0, 1, extraInfo: "инициализация...", showEta: false, forceRender: true);
            _hasRenderedOnce = false;
        }

        public void Report(long current, long total, string extraInfo = null, bool showEta = false, bool forceRender = false)
        {
            if (_completed)
                return;

            long nowMs = _stopwatch.ElapsedMilliseconds;
            bool isFinished = total > 0 && current >= total;

            if (!forceRender && _hasRenderedOnce && !isFinished && (nowMs - _lastRenderTickMs) < 80)
                return;

            _lastRenderTickMs = nowMs;
            _hasRenderedOnce = true;

            double ratio = total > 0 ? Math.Min(1.0, Math.Max(0.0, (double)current / total)) : 0.0;
            int filled = (int)Math.Round(ratio * _barWidth);
            string bar = new string('█', filled) + new string('░', _barWidth - filled);

            double elapsedSec = Math.Max(0.001, _stopwatch.Elapsed.TotalSeconds);
            string timeText = $"{elapsedSec:F1} с";

            if (showEta && current > 0 && current < total)
            {
                double remainingSec = elapsedSec * (total - current) / current;
                timeText += $" (ост. ~{FormatDuration(remainingSec)})";
            }

            string extraSegment = string.IsNullOrWhiteSpace(extraInfo) ? string.Empty : $" | {extraInfo}";
            string status = $"{_title}: [{bar}] {(ratio * 100.0):F1}% ({current:N0}/{total:N0}){extraSegment} | {timeText}";

            int maxWidth = GetSafeConsoleWidth();
            if (status.Length > maxWidth)
            {
                status = status.Substring(0, maxWidth);
            }

            if (status.Length < _lastLength)
            {
                status = status.PadRight(Math.Min(_lastLength, maxWidth));
            }
            _lastLength = status.Length;

            if (_canPositionCursor)
            {
                try
                {
                    Console.SetCursorPosition(0, Console.CursorTop);
                    Console.Write(status);
                }
                catch
                {
                    Console.Write("\r" + status);
                }
            }
            else
            {
                Console.Write("\r" + status);
            }

            if (isFinished)
            {
                Complete();
            }
        }

        /// <summary>
        /// Плавное обновление прогресса по шагам (батчам) внутри текущей эпохи.
        /// </summary>
        public void ReportTrainingStep(int currentEpoch, int totalEpochs, int currentBatch, int totalBatches, double currentLoss, double? bestLoss = null)
        {
            long totalSteps = (long)totalEpochs * totalBatches;
            long completedSteps = (long)(currentEpoch - 1) * totalBatches + currentBatch;

            string epochAndLoss = bestLoss.HasValue && !double.IsInfinity(bestLoss.Value)
                ? string.Format(CultureInfo.InvariantCulture, "Эп.{0}/{1} | Loss:{2:F5} (Best:{3:F5})", currentEpoch, totalEpochs, currentLoss, bestLoss.Value)
                : string.Format(CultureInfo.InvariantCulture, "Эп.{0}/{1} | Loss:{2:F5}", currentEpoch, totalEpochs, currentLoss);

            Report(completedSteps, totalSteps, extraInfo: epochAndLoss, showEta: true, forceRender: false);
        }

        public void ReportEpoch(int currentEpoch, int totalEpochs, double loss, double? bestLoss = null)
        {
            string lossInfo = bestLoss.HasValue && !double.IsInfinity(bestLoss.Value)
                ? string.Format(CultureInfo.InvariantCulture, "Loss: {0:F6} (Best: {1:F6})", loss, bestLoss.Value)
                : string.Format(CultureInfo.InvariantCulture, "Loss: {0:F6}", loss);

            Report(currentEpoch, totalEpochs, extraInfo: lossInfo, showEta: true, forceRender: true);
        }

        private static int GetSafeConsoleWidth()
        {
            try
            {
                int w = Console.WindowWidth;
                return w > 10 ? w - 1 : 79;
            }
            catch
            {
                return 79;
            }
        }

        private static string FormatDuration(double seconds)
        {
            if (seconds < 60.0)
                return $"{seconds:F0} с";

            TimeSpan ts = TimeSpan.FromSeconds(seconds);
            if (ts.TotalHours >= 1.0)
                return $"{(int)ts.TotalHours} ч {ts.Minutes:D2} м {ts.Seconds:D2} с";

            return $"{ts.Minutes} м {ts.Seconds:D2} с";
        }

        public void Complete()
        {
            if (_completed)
                return;

            _completed = true;
            _stopwatch.Stop();

            if (_canPositionCursor)
            {
                try
                {
                    Console.CursorVisible = true;
                }
                catch
                {
                }
            }

            Console.WriteLine();
        }

        public void Dispose()
        {
            Complete();
        }
    }
}
