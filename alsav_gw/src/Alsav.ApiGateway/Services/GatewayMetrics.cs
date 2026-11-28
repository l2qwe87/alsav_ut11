using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Alsav.ApiGateway.Services;

public sealed class GatewayMetrics : IDisposable
{
    public const string MeterName = "Alsav.ApiGateway";

    private readonly Meter _meter;

    public GatewayMetrics()
    {
        _meter = new Meter(MeterName, "1.0.0");
        Requests = _meter.CreateCounter<long>("http.server.request.count", "{request}", "Количество HTTP-запросов.");
        RequestDuration = _meter.CreateHistogram<double>("http.server.request.duration", "s", "Время выполнения HTTP-запроса.");
        _meter.CreateObservableCounter<double>("process.cpu.time", ObserveCpuTime, "s", "Время CPU, использованное процессом.");
        _meter.CreateObservableGauge<long>("process.memory.working_set", () => Environment.WorkingSet, "By", "Рабочий набор процесса в байтах.");
        _meter.CreateObservableGauge<long>("process.memory.private_bytes", ObservePrivateMemory, "By", "Приватная память процесса в байтах.");
    }

    public Counter<long> Requests { get; }

    public Histogram<double> RequestDuration { get; }

    public void Dispose() => _meter.Dispose();

    private static IEnumerable<Measurement<double>> ObserveCpuTime()
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        yield return new Measurement<double>(process.TotalProcessorTime.TotalSeconds);
    }

    private static long ObservePrivateMemory()
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        return process.PrivateMemorySize64;
    }
}
