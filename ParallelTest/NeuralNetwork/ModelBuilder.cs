using System;
using System.Collections.Generic;

namespace NeuralNetwork
{
    public class ModelBuilder
    {
        private readonly int _inputSize;
        private readonly List<(int Units, ActivationType Activation)> _layerConfigs = new List<(int, ActivationType)>();
        private int _seed = 42;
        private bool _enableParallel = true;

        /// <summary>
        /// Инициализирует построитель нейросети.
        /// </summary>
        /// <param name="inputSize">Количество входных нейронов.</param>
        /// <exception cref="ArgumentOutOfRangeException"></exception>
        public ModelBuilder(int inputSize)
        {
            if (inputSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(inputSize), "Input size must be positive.");

            _inputSize = inputSize;
        }

        public ModelBuilder WithSeed(int seed)
        {
            _seed = seed;
            return this;
        }

        /// <summary>
        /// Включает или отключает параллельные вычисления.
        /// </summary>
        /// <param name="enabled">Флаг параллельного выполнения.</param>
        /// <returns>Текущий экземпляр <see cref="ModelBuilder"/>.</returns>
        public ModelBuilder WithParallelExecution(bool enabled = true)
        {
            _enableParallel = enabled;
            return this;
        }

        public ModelBuilder AddDense(int units, ActivationType activation)
        {
            if (units <= 0)
                throw new ArgumentOutOfRangeException(nameof(units), "Layer units must be positive.");

            _layerConfigs.Add((units, activation));
            return this;
        }

        /// <summary>
        /// Добавляет полносвязный скрытый слой с функцией активации Mish.
        /// </summary>
        /// <param name="units">Количество нейронов в слое.</param>
        /// <returns>Текущий экземпляр <see cref="ModelBuilder"/> для продолжения сборки.</returns>
        public ModelBuilder AddMishLayer(int units) => AddDense(units, ActivationType.Mish);

        /// <summary>
        /// Добавляет полносвязный скрытый слой с функцией активации Swish.
        /// </summary>
        /// <param name="units">Количество нейронов в слое.</param>
        /// <returns>Текущий экземпляр <see cref="ModelBuilder"/> для продолжения сборки.</returns>
        public ModelBuilder AddSwishLayer(int units) => AddDense(units, ActivationType.Swish);

        /// <summary>
        /// Добавляет выходной слой с линейной функцией активации (подходит для задач регрессии без ограничения диапазона).
        /// </summary>
        /// <param name="units">Количество выходных нейронов (размерность выхода).</param>
        /// <returns>Текущий экземпляр <see cref="ModelBuilder"/> для продолжения сборки.</returns>
        public ModelBuilder AddLinearOutput(int units) => AddDense(units, ActivationType.Linear);

        /// <summary>
        /// Добавляет выходной слой с сигмоидной функцией активации (сжимает значения в диапазон от 0 до 1).
        /// </summary>
        /// <param name="units">Количество выходных нейронов (размерность выхода).</param>
        /// <returns>Текущий экземпляр <see cref="ModelBuilder"/> для продолжения сборки.</returns>
        public ModelBuilder AddSigmoidOutput(int units) => AddDense(units, ActivationType.Sigmoid);

        /// <summary>
        /// Собирает готовую нейросеть.
        /// </summary>
        /// <returns>Экземпляр <see cref="NeuralNet"/>.</returns>
        /// <exception cref="InvalidOperationException"></exception>
        public NeuralNet Build()
        {
            if (_layerConfigs.Count == 0)
                throw new InvalidOperationException("Cannot build a model with zero layers.");

            Random random = new Random(_seed);
            DenseLayer[] layers = new DenseLayer[_layerConfigs.Count];
            int currentInputSize = _inputSize;

            for (int i = 0; i < _layerConfigs.Count; i++)
            {
                var config = _layerConfigs[i];
                layers[i] = new DenseLayer(currentInputSize, config.Units, config.Activation, random);
                currentInputSize = config.Units;
            }

            return new NeuralNet(_inputSize, layers, _enableParallel);
        }
    }
}
