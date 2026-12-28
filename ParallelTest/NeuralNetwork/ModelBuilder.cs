namespace NeuralNetwork
{
    public class ModelBuilder
    {
        private readonly int INPUT_SIZE;
        private readonly List<Func<int, Random, ILayer>> LAYER_FACTORIES = new();
        private int _seed = 42;
        private ExecutionDevice _device = ExecutionDevice.Cpu;
        private double _gpuWorkloadRatio = 0.7;
        public string Name { get; }

        /// <summary>
        /// Инициализирует конструктор модели с заданным количеством входных признаков.
        /// </summary>
        /// <param name="inputSize">Количество входных нейронов (признаков).</param>
        /// <param name="name">Имя модели</param>
        /// <exception cref="ArgumentOutOfRangeException">Если <paramref name="inputSize"/> меньше или равен нулю.</exception>
        public ModelBuilder(int inputSize, string name)
        {
            Name = name;
            if (inputSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(inputSize), "Input size must be positive.");

            INPUT_SIZE = inputSize;
        }
        /// <summary>
        /// Задаёт начальное зерно генератора случайных чисел для воспроизводимой инициализации весов.
        /// </summary>
        /// <param name="seed">Значение зерна (seed).</param>
        /// <returns>Текущий экземпляр <see cref="ModelBuilder"/>.</returns>
        public ModelBuilder WithSeed(int seed)
        {
            _seed = seed;
            return this;
        }

        /// <summary>
        /// Выбирает устройство вычислений (один поток CPU, многопоточный CPU, GPU или гибридный режим CPU + GPU).
        /// </summary>
        /// <param name="device">Режим аппаратного ускорения.</param>
        /// <param name="gpuWorkloadRatio">Доля данных для GPU в гибридном режиме <see cref="ExecutionDevice.CpuAndGpu"/> (от 0.05 до 0.95).</param>
        /// <returns>Текущий экземпляр <see cref="ModelBuilder"/>.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Если <paramref name="gpuWorkloadRatio"/> находится вне интервала (0, 1).</exception>
        public ModelBuilder WithExecutionDevice(ExecutionDevice device, double gpuWorkloadRatio = 0.7)
        {
            if (gpuWorkloadRatio is <= 0.0 or >= 1.0)
                throw new ArgumentOutOfRangeException(nameof(gpuWorkloadRatio), "GPU workload ratio must be between 0 and 1.");

            _device = device;
            _gpuWorkloadRatio = gpuWorkloadRatio;
            return this;
        }

        /// <summary>
        /// Обратная совместимость: true -> ExecutionDevice.CPU, false -> ExecutionDevice.None.
        /// </summary>
        public ModelBuilder WithParallelExecution(bool enabled = true)
        {
            _device = enabled ? ExecutionDevice.Cpu : ExecutionDevice.None;
            return this;
        }

        /// <summary>
        /// Добавляет полносвязный слой с указанным числом нейронов и функцией активации.
        /// </summary>
        /// <param name="units">Количество нейронов в слое.</param>
        /// <param name="activation">Тип функции активации.</param>
        /// <returns>Текущий экземпляр <see cref="ModelBuilder"/>.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Если <paramref name="units"/> меньше или равен нулю.</exception>
        public ModelBuilder AddDense(int units, ActivationType activation)
        {
            if (units <= 0)
                throw new ArgumentOutOfRangeException(nameof(units), "Layer units must be positive.");

            LAYER_FACTORIES.Add((inSize, rng) => new DenseLayer(inSize, units, activation, rng));
            return this;
        }

        /// <summary>
        /// Добавляет полносвязный слой с функцией активации Mish.
        /// </summary>
        /// <param name="units">Количество нейронов в слое.</param>
        /// <returns>Текущий экземпляр <see cref="ModelBuilder"/>.</returns>
        public ModelBuilder AddMishLayer(int units) => AddDense(units, ActivationType.Mish);
        /// <summary>
        /// Добавляет полносвязный слой с функцией активации Swish.
        /// </summary>
        /// <param name="units">Количество нейронов в слое.</param>
        /// <returns>Текущий экземпляр <see cref="ModelBuilder"/>.</returns>
        public ModelBuilder AddSwishLayer(int units) => AddDense(units, ActivationType.Swish);
        /// <summary>
        /// Добавляет выходной полносвязный слой с линейной активацией (для задач регрессии).
        /// </summary>
        /// <param name="units">Количество выходных нейронов.</param>
        /// <returns>Текущий экземпляр <see cref="ModelBuilder"/>.</returns>
        public ModelBuilder AddLinearOutput(int units) => AddDense(units, ActivationType.Linear);

        /// <summary>
        /// Добавляет выходной полносвязный слой с сигмоидной активацией (диапазон выхода от 0 до 1).
        /// </summary>
        /// <param name="units">Количество выходных нейронов.</param>
        /// <returns>Текущий экземпляр <see cref="ModelBuilder"/>.</returns>
        public ModelBuilder AddSigmoidOutput(int units) => AddDense(units, ActivationType.Sigmoid);

        public ModelBuilder AddDropout(double dropRate = 0.2)
        {
            LAYER_FACTORIES.Add((inSize, rng) => new DropoutLayer(inSize, dropRate));
            return this;
        }

        public ModelBuilder AddBatchNorm(double momentum = 0.9, double epsilon = 1e-5)
        {
            LAYER_FACTORIES.Add((inSize, rng) => new BatchNormLayer(inSize, momentum, epsilon));
            return this;
        }

        public ModelBuilder AddLayerNorm(double epsilon = 1e-5)
        {
            LAYER_FACTORIES.Add((inSize, rng) => new LayerNormLayer(inSize, epsilon));
            return this;
        }

        public ModelBuilder AddResidualBlock(
            ActivationType hiddenActivation = ActivationType.Mish,
            ActivationType outputActivation = ActivationType.Swish)
        {
            LAYER_FACTORIES.Add((inSize, rng) => new ResidualLayer(inSize, hiddenActivation, outputActivation, rng));
            return this;
        }
        /// <summary>
        /// Собирает и инициализирует готовую модель <see cref="NeuralNetModel"/> по заданной конфигурации слоёв.
        /// </summary>
        /// <returns>Собранный экземпляр <see cref="NeuralNetModel"/>.</returns>
        /// <exception cref="InvalidOperationException">Если в модель не добавлено ни одного слоя.</exception>
        public NeuralNetModel Build()
        {
            if (LAYER_FACTORIES.Count == 0)
                throw new InvalidOperationException("Cannot build a model with zero layers.");

            Random random = new(_seed);
            ILayer[] layers = new ILayer[LAYER_FACTORIES.Count];
            int currentInputSize = INPUT_SIZE;

            for (int i = 0; i < LAYER_FACTORIES.Count; i++)
            {
                ILayer layer = LAYER_FACTORIES[i](currentInputSize, random);
                layers[i] = layer;
                currentInputSize = layer.OutputSize;
            }

            return new NeuralNetModel(INPUT_SIZE, layers, Name, _device, _seed, _gpuWorkloadRatio);
        }
    }
}
