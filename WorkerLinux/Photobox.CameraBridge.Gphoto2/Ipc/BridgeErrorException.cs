using System;

namespace Photobox.CameraBridge.Gphoto2.Ipc;

public sealed class BridgeErrorException : Exception
{
    public string ErrorCode { get; }

    public BridgeErrorException(string errorCode, string message) : base(message)
    {
        ErrorCode = errorCode;
    }
}
