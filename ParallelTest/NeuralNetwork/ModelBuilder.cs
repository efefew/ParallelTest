using System;
using System.Collections.Generic;

namespace NeuralNetwork
{
    public class ModelBuilder
    {
        private readonly int _inputSize;
        private readonly List<Func<int, Random, ILayer>> _layerFactories = new List<Func<int, Random, ILayer>>();
        private int _seed = 42;
        private bool _enableParallel = true;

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

        public ModelBuilder WithParallelExecution(bool enabled = true)
        {
            _enableParallel = enabled;
            return this;
        }

        public ModelBuilder AddDense(int units, ActivationType activation)
        {
            if (units <= 0)
                throw new ArgumentOutOfRangeException(nameof(units), "Layer units must be positive.");

            _layerFactories.Add((inSize, rng) => new DenseLayer(inSize, units, activation, rng));
            return this;
        }

        public ModelBuilder AddMishLayer(int units) => AddDense(units, ActivationType.Mish);

        public ModelBuilder AddSwishLayer(int units) => AddDense(units, ActivationType.Swish);

        public ModelBuilder AddLinearOutput(int units) => AddDense(units, ActivationType.Linear);

        public ModelBuilder AddSigmoidOutput(int units) => AddDense(units, ActivationType.Sigmoid);

        /// <summary>
        /// Добавляет слой Dropout для регуляризации (вероятность отключения нейрона dropRate в [0, 1)).
        /// </summary>
        public ModelBuilder AddDropout(double dropRate = 0.2)
        {
            _layerFactories.Add((inSize, rng) => new DropoutLayer(inSize, dropRate));
            return this;
        }

        /// <summary>
        /// Добавляет слой пакетной нормализации (Batch Normalization 1D).
        /// </summary>
        public ModelBuilder AddBatchNorm(double momentum = 0.9, double epsilon = 1e-5)
        {
            _layerFactories.Add((inSize, rng) => new BatchNormLayer(inSize, momentum, epsilon));
            return this;
        }

        /// <summary>
        /// Добавляет слой нормализации по признакам одного примера (Layer Normalization).
        /// </summary>
        public ModelBuilder AddLayerNorm(double epsilon = 1e-5)
        {
            _layerFactories.Add((inSize, rng) => new LayerNormLayer(inSize, epsilon));
            return this;
        }

        /// <summary>
        /// Добавляет остаточный ResNet-блок с Skip Connection (размерность входа и выхода совпадает).
        /// </summary>
        public ModelBuilder AddResidualBlock(
            ActivationType hiddenActivation = ActivationType.Mish,
            ActivationType outputActivation = ActivationType.Swish)
        {
            _layerFactories.Add((inSize, rng) => new ResidualLayer(inSize, hiddenActivation, outputActivation, rng));
            return this;
        }

        public NeuralNet Build()
        {
            if (_layerFactories.Count == 0)
                throw new InvalidOperationException("Cannot build a model with zero layers.");

            Random random = new Random(_seed);
            ILayer[] layers = new ILayer[_layerFactories.Count];
            int currentInputSize = _inputSize;

            for (int i = 0; i < _layerFactories.Count; i++)
            {
                ILayer layer = _layerFactories[i](currentInputSize, random);
                layers[i] = layer;
                currentInputSize = layer.OutputSize;
            }

            return new NeuralNet(_inputSize, layers, _enableParallel, _seed);
        }
    }
}
