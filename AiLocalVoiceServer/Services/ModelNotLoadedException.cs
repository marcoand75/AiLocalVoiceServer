using System;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// Thrown when an inference endpoint is called but the required model files
/// are not present or the engine failed to load.
/// </summary>
public class ModelNotLoadedException : Exception
{
    public ModelNotLoadedException(string message) : base(message)
    {
    }
}
