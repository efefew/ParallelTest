using System.Text;

namespace NeuralNetwork
{
    public enum ScalingMode
    {
        MinMaxZeroToOne,
        MinMaxMinusOneToOne,
        StandardZScore
    }

    public class DataScaler
    {
        private const string FILE_MAGIC = "NNSCALE2";

        public ScalingMode Mode { get; }
        public int FeatureCount { get; }
        public bool[] LogFeatures { get; }

        public double[] MinValues { get; }
        public double[] MaxValues { get; }
        public double[] MeanValues { get; }
        public double[] StdValues { get; }

        public bool IsFitted { get; private set; }

        public DataScaler(int featureCount, ScalingMode mode = ScalingMode.MinMaxMinusOneToOne, int[]? logFeatureIndices = null)
        {
            if (featureCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(featureCount), "Feature count must be positive.");

            FeatureCount = featureCount;
            Mode = mode;
            LogFeatures = new bool[featureCount];

            if (logFeatureIndices != null)
            {
                foreach (int idx in logFeatureIndices)
                {
                    if (idx >= 0 && idx < featureCount)
                        LogFeatures[idx] = true;
                }
            }

            MinValues = new double[featureCount];
            MaxValues = new double[featureCount];
            MeanValues = new double[featureCount];
            StdValues = new double[featureCount];
        }
        public void SetManualBounds(double[] minValues, double[] maxValues)
        {
            if (minValues == null || maxValues == null)
                throw new ArgumentNullException();
            if (minValues.Length != FeatureCount || maxValues.Length != FeatureCount)
                throw new ArgumentException($"Ожидалась длина {FeatureCount}.");

            for (int i = 0; i < FeatureCount; i++)
            {
                if (maxValues[i] < minValues[i])
                    throw new ArgumentException($"Max ({maxValues[i]}) меньше Min ({minValues[i]}) для признака #{i}.");

                MinValues[i] = PreProcess(minValues[i], i);
                MaxValues[i] = PreProcess(maxValues[i], i);
            }
            IsFitted = true;
        }


        private double PreProcess(double val, int f)
            => LogFeatures[f] ? Math.Log(Math.Max(0.0, val) + 1.0) : val;

        private double PostProcess(double val, int f)
            => LogFeatures[f] ? Math.Max(0.0, Math.Exp(val) - 1.0) : val;

        public void Fit(double[][] data)
        {
            if (data == null || data.Length == 0)
                throw new ArgumentException("Dataset cannot be null or empty.", nameof(data));

            int sampleCount = data.Length;

            for (int f = 0; f < FeatureCount; f++)
            {
                MinValues[f] = double.PositiveInfinity;
                MaxValues[f] = double.NegativeInfinity;
                MeanValues[f] = 0.0;
                StdValues[f] = 0.0;
            }

            for (int i = 0; i < sampleCount; i++)
            {
                double[] row = data[i];
                if (row == null || row.Length != FeatureCount)
                    throw new ArgumentException($"Row {i} must have length {FeatureCount}.");

                for (int f = 0; f < FeatureCount; f++)
                {
                    double val = PreProcess(row[f], f);
                    if (val < MinValues[f]) MinValues[f] = val;
                    if (val > MaxValues[f]) MaxValues[f] = val;
                    MeanValues[f] += val;
                }
            }

            for (int f = 0; f < FeatureCount; f++)
                MeanValues[f] /= sampleCount;

            for (int i = 0; i < sampleCount; i++)
            {
                double[] row = data[i];
                for (int f = 0; f < FeatureCount; f++)
                {
                    double diff = PreProcess(row[f], f) - MeanValues[f];
                    StdValues[f] += diff * diff;
                }
            }

            for (int f = 0; f < FeatureCount; f++)
                StdValues[f] = Math.Sqrt(StdValues[f] / sampleCount);

            IsFitted = true;
        }

        public bool IsInBounds(double[] rawSample, double toleranceRatio = 0.02)
        {
            EnsureFitted();
            if (rawSample == null || rawSample.Length != FeatureCount)
            {
                Message.Normal($"Sample must have length {FeatureCount}. Provided length: {rawSample?.Length ?? 0}.");
                return false;
            }

            for (int f = 0; f < FeatureCount; f++)
            {
                double val = PreProcess(rawSample[f], f);
                double margin = (MaxValues[f] - MinValues[f]) * toleranceRatio;
                if (val < MinValues[f] - margin || val > MaxValues[f] + margin)
                {
                    Message.Normal($"Признак #{f}: значение {rawSample[f]} (лог: {val}) выходит за пределы [{MinValues[f]}, {MaxValues[f]}] с допуском {toleranceRatio * 100}%.");
                    return false;
                }
            }
            return true;
        }

        public double[] Transform(double[] sample)
        {
            EnsureFitted();
            if (sample == null || sample.Length != FeatureCount)
                throw new ArgumentException($"Sample must have length {FeatureCount}.", nameof(sample));

            double[] result = new double[FeatureCount];

            for (int f = 0; f < FeatureCount; f++)
            {
                double val = PreProcess(sample[f], f);
                switch (Mode)
                {
                    case ScalingMode.MinMaxZeroToOne:
                        {
                            double range = MaxValues[f] - MinValues[f];
                            result[f] = Math.Abs(range) < 1e-12 ? 0.0 : (val - MinValues[f]) / range;
                            break;
                        }
                    case ScalingMode.MinMaxMinusOneToOne:
                        {
                            double range = MaxValues[f] - MinValues[f];
                            result[f] = Math.Abs(range) < 1e-12 ? 0.0 : 2.0 * (val - MinValues[f]) / range - 1.0;
                            break;
                        }
                    case ScalingMode.StandardZScore:
                        {
                            result[f] = StdValues[f] < 1e-12 ? 0.0 : (val - MeanValues[f]) / StdValues[f];
                            break;
                        }
                    default:
                        throw new ArgumentOutOfRangeException();
                }
            }

            return result;
        }

        public double[][] Transform(double[][] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            double[][] result = new double[data.Length][];
            for (int i = 0; i < data.Length; i++)
                result[i] = Transform(data[i]);
            return result;
        }

        public double[][] FitTransform(double[][] data)
        {
            Fit(data);
            return Transform(data);
        }

        public double[] InverseTransform(double[] scaledSample)
        {
            EnsureFitted();
            if (scaledSample == null || scaledSample.Length != FeatureCount)
                throw new ArgumentException($"Sample must have length {FeatureCount}.", nameof(scaledSample));

            double[] result = new double[FeatureCount];

            for (int f = 0; f < FeatureCount; f++)
            {
                double unscaled;
                double val = scaledSample[f];
                switch (Mode)
                {
                    case ScalingMode.MinMaxZeroToOne:
                        {
                            double range = MaxValues[f] - MinValues[f];
                            unscaled = val * range + MinValues[f];
                            break;
                        }
                    case ScalingMode.MinMaxMinusOneToOne:
                        {
                            double range = MaxValues[f] - MinValues[f];
                            unscaled = ((val + 1.0) * 0.5) * range + MinValues[f];
                            break;
                        }
                    case ScalingMode.StandardZScore:
                        {
                            unscaled = val * StdValues[f] + MeanValues[f];
                            break;
                        }
                    default:
                        throw new ArgumentOutOfRangeException();
                }
                result[f] = PostProcess(unscaled, f);
            }

            return result;
        }

        public double[][] InverseTransform(double[][] scaledData)
        {
            if (scaledData == null) throw new ArgumentNullException(nameof(scaledData));
            double[][] result = new double[scaledData.Length][];
            for (int i = 0; i < scaledData.Length; i++)
                result[i] = InverseTransform(scaledData[i]);
            return result;
        }

        public void Save(string filePath)
        {
            EnsureFitted();
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path cannot be empty.", nameof(filePath));

            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            using FileStream fs = new(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
            using BinaryWriter writer = new(fs, Encoding.UTF8);
            writer.Write(FILE_MAGIC);
            writer.Write(FeatureCount);
            writer.Write((int)Mode);

            for (int f = 0; f < FeatureCount; f++)
            {
                writer.Write(LogFeatures[f]);
                writer.Write(MinValues[f]);
                writer.Write(MaxValues[f]);
                writer.Write(MeanValues[f]);
                writer.Write(StdValues[f]);
            }
        }

        public static DataScaler Load(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path cannot be empty.", nameof(filePath));

            using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using BinaryReader reader = new(fs, Encoding.UTF8);
            string magic = reader.ReadString();
            if (magic != FILE_MAGIC)
                throw new InvalidDataException("Invalid DataScaler file format (expected NNSCALE2).");

            int featureCount = reader.ReadInt32();
            ScalingMode mode = (ScalingMode)reader.ReadInt32();

            DataScaler scaler = new(featureCount, mode);
            for (int f = 0; f < featureCount; f++)
            {
                scaler.LogFeatures[f] = reader.ReadBoolean();
                scaler.MinValues[f] = reader.ReadDouble();
                scaler.MaxValues[f] = reader.ReadDouble();
                scaler.MeanValues[f] = reader.ReadDouble();
                scaler.StdValues[f] = reader.ReadDouble();
            }

            scaler.IsFitted = true;
            return scaler;
        }

        private void EnsureFitted()
        {
            if (!IsFitted)
                throw new InvalidOperationException("DataScaler must be fitted before transforming data.");
        }
    }
}
