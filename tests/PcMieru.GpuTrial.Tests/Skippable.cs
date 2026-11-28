using Xunit.Abstractions;
using Xunit.Sdk;

// One card, one trial at a time: the tests of this assembly never run side by side.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PcMieru.GpuTrial.Tests;

/// <summary>
/// Thrown by a trial that finds out, at run time, that this machine is not the one it is for (no single RTX 5070). xunit 2 has no run-time skip,
/// so <see cref="TrialFactAttribute"/> turns a failure that carries this exception into a skip with the reason as its message.
/// </summary>
internal sealed class TrialSkipException(string reason) : Exception(reason);

/// <summary>A fact that may skip itself at run time by throwing <see cref="TrialSkipException"/>.</summary>
[XunitTestCaseDiscoverer("PcMieru.GpuTrial.Tests.TrialFactDiscoverer", "PcMieru.GpuTrial.Tests")]
[AttributeUsage(AttributeTargets.Method)]
public sealed class TrialFactAttribute : FactAttribute;

public sealed class TrialFactDiscoverer(IMessageSink diagnosticMessageSink) : IXunitTestCaseDiscoverer
{
    public IEnumerable<IXunitTestCase> Discover(ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo factAttribute)
    {
        yield return new TrialTestCase(diagnosticMessageSink, discoveryOptions.MethodDisplayOrDefault(), discoveryOptions.MethodDisplayOptionsOrDefault(), testMethod);
    }
}

public sealed class TrialTestCase : XunitTestCase
{
    [Obsolete("Called by the de-serializer; should only be called by deriving classes for de-serialization purposes")]
    public TrialTestCase()
    {
    }

    public TrialTestCase(IMessageSink diagnosticMessageSink, TestMethodDisplay defaultMethodDisplay, TestMethodDisplayOptions defaultMethodDisplayOptions, ITestMethod testMethod, object[]? testMethodArguments = null)
        : base(diagnosticMessageSink, defaultMethodDisplay, defaultMethodDisplayOptions, testMethod, testMethodArguments)
    {
    }

    public override async Task<RunSummary> RunAsync(IMessageSink diagnosticMessageSink, IMessageBus messageBus, object[] constructorArguments, ExceptionAggregator aggregator, CancellationTokenSource cancellationTokenSource)
    {
        var bus = new SkipBus(messageBus);
        var summary = await base.RunAsync(diagnosticMessageSink, bus, constructorArguments, aggregator, cancellationTokenSource).ConfigureAwait(false);
        if (bus.Skipped > 0)
        {
            summary.Failed -= bus.Skipped;
            summary.Skipped += bus.Skipped;
        }

        return summary;
    }

    private sealed class SkipBus(IMessageBus inner) : IMessageBus
    {
        private int _skipped;

        public int Skipped => Volatile.Read(ref _skipped);

        public bool QueueMessage(IMessageSinkMessage message)
        {
            if (message is ITestFailed failed && failed.ExceptionTypes.Length > 0 && failed.ExceptionTypes[0] == typeof(TrialSkipException).FullName)
            {
                Interlocked.Increment(ref _skipped);
                return inner.QueueMessage(new TestSkipped(failed.Test, failed.Messages[0]));
            }

            return inner.QueueMessage(message);
        }

        public void Dispose()
        {
        }
    }
}
