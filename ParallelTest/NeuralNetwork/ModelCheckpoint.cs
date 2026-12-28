using System.Globalization;

namespace NeuralNetwork
{
    /// <summary>
    /// Автоматический чекпоинт обучения: отслеживает минимальное значение ошибки (Loss)
    /// и безопасно сохраняет лучшие веса модели на диск с метаданными.
    /// </summary>
    public sealed class ModelCheckpoint
    {
        private readonly NeuralNetModel MODEL;
        private readonly string BEST_MODEL_PATH;
        private readonly string TEMP_MODEL_PATH;
        private readonly string INFO_PATH;

        public double BestLoss { get; private set; } = double.PositiveInfinity;
        public int BestEpoch { get; private set; } = -1;
        public int SaveCount { get; private set; }

        public ModelCheckpoint(NeuralNetModel model)
        {
            string modelName = model.Name;
            MODEL = model ?? throw new ArgumentNullException(nameof(model));
            if (string.IsNullOrWhiteSpace(modelName))
                throw new ArgumentException("Имя модели не может быть пустым.", nameof(modelName));

            BEST_MODEL_PATH = $@".\{modelName}\{modelName}.nn";
            TEMP_MODEL_PATH = $@".\{modelName}\{modelName}.nn.tmp";
            INFO_PATH = $@".\{modelName}\{modelName}_checkpoint.txt";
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
            MODEL.Save(TEMP_MODEL_PATH);

            if (File.Exists(BEST_MODEL_PATH))
                File.Delete(BEST_MODEL_PATH);

            File.Move(TEMP_MODEL_PATH, BEST_MODEL_PATH);

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "BestEpoch={0}; BestLoss={1:G17}; SavedAtUtc={2:O}",
                epoch,
                loss,
                DateTime.UtcNow);

            File.WriteAllText(INFO_PATH, summary);
        }
    }
}
