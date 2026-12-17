using System;
using System.Globalization;
using System.IO;

namespace NeuralNetwork
{
    /// <summary>
    /// Автоматический чекпоинт обучения: отслеживает минимальное значение ошибки (Loss)
    /// и безопасно сохраняет лучшие веса модели на диск с метаданными.
    /// </summary>
    public sealed class ModelCheckpoint
    {
        private readonly NeuralNet _model;
        private readonly string _bestModelPath;
        private readonly string _tempModelPath;
        private readonly string _infoPath;

        public double BestLoss { get; private set; } = double.PositiveInfinity;
        public int BestEpoch { get; private set; } = -1;
        public int SaveCount { get; private set; }

        public ModelCheckpoint(NeuralNet model, string modelName)
        {
            _model = model ?? throw new ArgumentNullException(nameof(model));
            if (string.IsNullOrWhiteSpace(modelName))
                throw new ArgumentException("Имя модели не может быть пустым.", nameof(modelName));

            _bestModelPath = $"{modelName}.nn";
            _tempModelPath = $"{modelName}.nn.tmp";
            _infoPath = $"{modelName}_checkpoint.txt";
        }

        /// <summary>
        /// Вызывается в конце каждой эпохи. Если ошибка улучшилась (и не равна NaN/Infinity),
        /// атомарно перезаписывает файл лучшей модели на диске.
        /// </summary>
        public bool OnEpochEnd(int epoch, double loss)
        {
            if (double.IsNaN(loss) || double.IsInfinity(loss))
                return false;

            if (loss < BestLoss)
            {
                BestLoss = loss;
                BestEpoch = epoch;
                SaveCount++;

                SaveAtomically(epoch, loss);
                return true;
            }

            return false;
        }

        private void SaveAtomically(int epoch, double loss)
        {
            // Сначала пишем во временный файл, затем заменяем основной — защита от повреждения при прерывании
            _model.Save(_tempModelPath);

            if (File.Exists(_bestModelPath))
                File.Delete(_bestModelPath);

            File.Move(_tempModelPath, _bestModelPath);

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "BestEpoch={0}; BestLoss={1:G17}; SavedAtUtc={2:O}",
                epoch,
                loss,
                DateTime.UtcNow);

            File.WriteAllText(_infoPath, summary);
        }
    }
}
