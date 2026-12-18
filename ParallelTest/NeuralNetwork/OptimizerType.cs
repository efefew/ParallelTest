namespace NeuralNetwork
{
    /// <summary>
    /// Тип оптимизатора градиентного спуска.
    /// </summary>
    public enum OptimizerType
    {
        /// <summary>
        /// Классический стохастический градиентный спуск (SGD).
        /// </summary>
        SGD = 0,

        /// <summary>
        /// Стохастический градиентный спуск с импульсом (SGD + Momentum).
        /// </summary>
        SGDMomentum = 1,

        /// <summary>
        /// Ускоренный импульсный метод Нестерова (Nesterov Accelerated Gradient).
        /// </summary>
        Nesterov = 2,

        /// <summary>
        /// Адаптивный алгоритм RMSprop с экспоненциальным скользящим средним квадратов градиентов.
        /// </summary>
        RMSprop = 3,

        /// <summary>
        /// Адаптивный оптимизатор моментов Adam.
        /// </summary>
        Adam = 4,

        /// <summary>
        /// Adam с развязанной регуляризацией весов (Decoupled Weight Decay).
        /// </summary>
        AdamW = 5
    }
}
