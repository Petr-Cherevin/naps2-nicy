namespace NAPS2.Images;

internal record RotationOptions(int Method, bool Precise, bool Preserve, int Compression, int Quality, int Fallback,
    Action<string> Report);
