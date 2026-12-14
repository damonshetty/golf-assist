using System.Diagnostics;
using System.Text.Json;
using OpenTelemetry;
using OpenTelemetry.Metrics;

namespace GolfAssist.Api;

/// <summary>
/// Zero-cost local sink (GolfAssist:Telemetry:Exporter=file): finished spans from the GolfAssist source and each metric
/// export are appended as one JSON object per line to GolfAssist:Telemetry:FilePath (default telemetry/golf-assist-otel.jsonl).
/// Works offline in mock mode with no collector, no Docker and no Azure. Span attributes never carry question text.
/// </summary>
public sealed class JsonLinesFile
{
    private readonly object _lock = new();
    public string Path { get; }
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public JsonLinesFile(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
    }

    public void Write(object o)
    {
        var line = JsonSerializer.Serialize(o, Json) + "\n";
        lock (_lock) File.AppendAllText(Path, line);
    }
}

public sealed class JsonFileActivityExporter(JsonLinesFile file) : BaseExporter<Activity>
{
    public override ExportResult Export(in Batch<Activity> batch)
    {
        try
        {
            foreach (var a in batch)
            {
                if (a.Source.Name != GolfAssist.Core.Observability.Telemetry.Name) continue;
                file.Write(new
                {
                    kind = "span",
                    name = a.DisplayName,
                    trace_id = a.TraceId.ToHexString(),
                    span_id = a.SpanId.ToHexString(),
                    parent_span_id = a.ParentSpanId == default ? null : a.ParentSpanId.ToHexString(),
                    start = a.StartTimeUtc,
                    duration_ms = Math.Round(a.Duration.TotalMilliseconds, 3),
                    status = a.Status.ToString(),
                    attributes = a.TagObjects.ToDictionary(t => t.Key, t => t.Value?.ToString()),
                });
            }
            return ExportResult.Success;
        }
        catch (IOException) { return ExportResult.Failure; }
    }
}

public sealed class JsonFileMetricExporter(JsonLinesFile file) : BaseExporter<Metric>
{
    public override ExportResult Export(in Batch<Metric> batch)
    {
        try
        {
            foreach (var m in batch)
            {
                if (m.MeterName != GolfAssist.Core.Observability.Telemetry.Name) continue;
                long count = 0; double sum = 0; double? last = null;
                var points = new List<object>();
                foreach (ref readonly var p in m.GetMetricPoints())
                {
                    var tags = new Dictionary<string, string?>();
                    foreach (var t in p.Tags) tags[t.Key] = t.Value?.ToString();
                    switch (m.MetricType)
                    {
                        case MetricType.LongSum or MetricType.LongSumNonMonotonic:
                            points.Add(new { tags, value = p.GetSumLong() }); count += p.GetSumLong(); break;
                        case MetricType.DoubleSum or MetricType.DoubleSumNonMonotonic:
                            points.Add(new { tags, value = p.GetSumDouble() }); sum += p.GetSumDouble(); break;
                        case MetricType.Histogram or MetricType.ExponentialHistogram:
                            var c = p.GetHistogramCount(); var s = p.GetHistogramSum();
                            points.Add(new { tags, count = c, sum = Math.Round(s, 6), mean = c > 0 ? Math.Round(s / c, 6) : (double?)null });
                            count += c; sum += s; break;
                        case MetricType.LongGauge:
                            points.Add(new { tags, value = p.GetGaugeLastValueLong() }); last = p.GetGaugeLastValueLong(); break;
                        case MetricType.DoubleGauge:
                            points.Add(new { tags, value = p.GetGaugeLastValueDouble() }); last = p.GetGaugeLastValueDouble(); break;
                    }
                }
                file.Write(new { kind = "metric", name = m.Name, unit = m.Unit, type = m.MetricType.ToString(), at = DateTimeOffset.UtcNow, count, sum = Math.Round(sum, 6), last, points });
            }
            return ExportResult.Success;
        }
        catch (IOException) { return ExportResult.Failure; }
    }
}
