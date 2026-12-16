using System;

namespace NeuralNetwork
{
    public enum ActivationType
    {
        Linear,
        Sigmoid,
        Tanh,
        ReLU,
        Swish,
        Mish
    }

    public static class Activations
    {
        public static double Activate(double x, ActivationType type)
        {
            switch (type)
            {
                case ActivationType.Linear:
                    return x;
                case ActivationType.Sigmoid:
                    return Sigmoid(x);
                case ActivationType.Tanh:
                    return Math.Tanh(x);
                case ActivationType.ReLU:
                    return x > 0.0 ? x : 0.0;
                case ActivationType.Swish:
                    return Swish(x);
                case ActivationType.Mish:
                    return Mish(x);
                default:
                    throw new ArgumentOutOfRangeException(nameof(type), type, null);
            }
        }

        public static double Derivative(double x, ActivationType type)
        {
            switch (type)
            {
                case ActivationType.Linear:
                    return 1.0;
                case ActivationType.Sigmoid:
                    double s = Sigmoid(x);
                    return s * (1.0 - s);
                case ActivationType.Tanh:
                    double t = Math.Tanh(x);
                    return 1.0 - t * t;
                case ActivationType.ReLU:
                    return x > 0.0 ? 1.0 : 0.0;
                case ActivationType.Swish:
                    return SwishDerivative(x);
                case ActivationType.Mish:
                    return MishDerivative(x);
                default:
                    throw new ArgumentOutOfRangeException(nameof(type), type, null);
            }
        }

        private static double Sigmoid(double x)
        {
            if (x >= 0.0)
            {
                double z = Math.Exp(-x);
                return 1.0 / (1.0 + z);
            }
            else
            {
                double z = Math.Exp(x);
                return z / (1.0 + z);
            }
        }

        private static double Log1p(double x)
        {
            if (Math.Abs(x) < 1e-4)
            {
                return x - 0.5 * x * x + (x * x * x) / 3.0;
            }
            return Math.Log(1.0 + x);
        }

        private static double Softplus(double x)
        {
            if (x > 20.0) return x;
            if (x < -20.0) return Math.Exp(x);
            return Log1p(Math.Exp(x));
        }

        public static double Swish(double x)
        {
            return x * Sigmoid(x);
        }

        public static double SwishDerivative(double x)
        {
            double s = Sigmoid(x);
            double fx = x * s;
            return fx + s * (1.0 - fx);
        }

        public static double Mish(double x)
        {
            return x * Math.Tanh(Softplus(x));
        }

        public static double MishDerivative(double x)
        {
            if (x > 20.0) return 1.0;
            if (x < -20.0) return 0.0;

            double expX = Math.Exp(x);
            double omega = 4.0 * (x + 1.0) + 4.0 * expX * expX + expX * expX * expX + expX * (4.0 * x + 6.0);
            double delta = 2.0 * expX + expX * expX + 2.0;
            return (expX * omega) / (delta * delta);
        }
    }
}
