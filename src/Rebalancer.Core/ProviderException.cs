using System;

namespace Rebalancer.Core;

/// <summary>An exception that indicates a problem instantiating a provider</summary>
[Obsolete("Not used by Rebalancer; removed in 8.0 (ADR-0050).")]
public class ProviderException : Exception
{
    public ProviderException(string message)
        : base(message)
    {
    }
}
