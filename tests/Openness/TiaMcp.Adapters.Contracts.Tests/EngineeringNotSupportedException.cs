using System;

namespace Siemens.Engineering;

public sealed class EngineeringNotSupportedException : Exception
{
    public EngineeringNotSupportedException(string message) : base(message) { }
}
