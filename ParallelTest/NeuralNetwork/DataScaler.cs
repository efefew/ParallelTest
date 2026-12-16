using System;
using System.IO;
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
        private const string FileMagic = "NNSCALE1";

        public ScalingMode Mode { get; }
        public int FeatureCount { get; }

        public double[] MinValues { get; }
        public double[] MaxValues { get; }
        public double[] MeanValues { get; }
        public double[] StdValues { get; }

        public bool IsFitted { get; private set; }

        public DataScaler(int featureCount, ScalingMode mode = ScalingMode.MinMaxMinusOneToOne)
        {
            if (featureCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(featureCount), "Feature count must be positive.");

            FeatureCount = featureCount;
            Mode = mode;

            MinValues = new double[featureCount];
            MaxValues = new double[featureCount];
            MeanValues = new double[featureCount];
            StdValues = new double[featureCount];
        }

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
                    double val = row[f];
                    if (val < MinValues[f]) MinValues[f] = val;
                    if (val > MaxValues[f]) MaxValues[f] = val;
                    MeanValues[f] += val;
                }
            }

            for (int f = 0; f < FeatureCount; f++)
            {
                MeanValues[f] /= sampleCount;
            }

            for (int i = 0; i < sampleCount; i++)
            {
                double[] row = data[i];
                for (int f = 0; f < FeatureCount; f++)
                {
                    double diff = row[f] - MeanValues[f];
                    StdValues[f] += diff * diff;
                }
            }

            for (int f = 0; f < FeatureCount; f++)
            {
                StdValues[f] = Math.Sqrt(StdValues[f] / sampleCount);
            }

            IsFitted = true;
        }

        public double[] Transform(double[] sample)
        {
            EnsureFitted();
            if (sample == null || sample.Length != FeatureCount)
                throw new ArgumentException($"Sample must have length {FeatureCount}.", nameof(sample));

            double[] result = new double[FeatureCount];

            for (int f = 0; f < FeatureCount; f++)
            {
                double val = sample[f];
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
            {
                result[i] = Transform(data[i]);
            }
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
                double val = scaledSample[f];
                switch (Mode)
                {
                    case ScalingMode.MinMaxZeroToOne:
                    {
                        double range = MaxValues[f] - MinValues[f];
                        result[f] = val * range + MinValues[f];
                        break;
                    }
                    case ScalingMode.MinMaxMinusOneToOne:
                    {
                        double range = MaxValues[f] - MinValues[f];
                        result[f] = ((val + 1.0) * 0.5) * range + MinValues[f];
                        break;
                    }
                    case ScalingMode.StandardZScore:
                    {
                        result[f] = val * StdValues[f] + MeanValues[f];
                        break;
                    }
                    default:
                        throw new ArgumentOutOfRangeException();
                }
            }

            return result;
        }

        public double[][] InverseTransform(double[][] scaledData)
        {
            if (scaledData == null) throw new ArgumentNullException(nameof(scaledData));

            double[][] result = new double[scaledData.Length][];
            for (int i = 0; i < scaledData.Length; i++)
            {
                result[i] = InverseTransform(scaledData[i]);
            }
            return result;
        }

        public void Save(string filePath)
        {
            EnsureFitted();
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path cannot be empty.", nameof(filePath));

            using (FileStream fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (BinaryWriter writer = new BinaryWriter(fs, Encoding.UTF8))
            {
                writer.Write(FileMagic);
                writer.Write(FeatureCount);
                writer.Write((int)Mode);

                for (int f = 0; f < FeatureCount; f++)
                {
                    writer.Write(MinValues[f]);
                    writer.Write(MaxValues[f]);
                    writer.Write(MeanValues[f]);
                    writer.Write(StdValues[f]);
                }
            }
        }

        public static DataScaler Load(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path cannot be empty.", nameof(filePath));

            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (BinaryReader reader = new BinaryReader(fs, Encoding.UTF8))
            {
                string magic = reader.ReadString();
                if (magic != FileMagic)
                    throw new InvalidDataException("Invalid DataScaler file format.");

                int featureCount = reader.ReadInt32();
                ScalingMode mode = (ScalingMode)reader.ReadInt32();

                DataScaler scaler = new DataScaler(featureCount, mode);
                for (int f = 0; f < featureCount; f++)
                {
                    scaler.MinValues[f] = reader.ReadDouble();
                    scaler.MaxValues[f] = reader.ReadDouble();
                    scaler.MeanValues[f] = reader.ReadDouble();
                    scaler.StdValues[f] = reader.ReadDouble();
                }

                scaler.IsFitted = true;
                return scaler;
            }
        }

        private void EnsureFitted()
        {
            if (!IsFitted)
                throw new InvalidOperationException("DataScaler must be fitted before transforming data.");
        }
    }
}
