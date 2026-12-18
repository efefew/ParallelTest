using System.IO;

namespace NeuralNetwork
{
    internal static class LayerSerializer
    {
        public static ILayer ReadFrom(BinaryReader reader)
        {
            LayerType type = (LayerType)reader.ReadInt32();
            switch (type)
            {
                case LayerType.Dense:
                    return DenseLayer.ReadPayload(reader);
                case LayerType.Dropout:
                    return DropoutLayer.ReadPayload(reader);
                case LayerType.BatchNorm:
                    return BatchNormLayer.ReadPayload(reader);
                case LayerType.LayerNorm:
                    return LayerNormLayer.ReadPayload(reader);
                case LayerType.Residual:
                    return ResidualLayer.ReadPayload(reader);
                default:
                    throw new InvalidDataException($"Unknown layer type: {type}.");
            }
        }
    }
}
