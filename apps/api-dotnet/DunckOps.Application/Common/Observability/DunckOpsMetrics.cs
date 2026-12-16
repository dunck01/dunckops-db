using System.Diagnostics.Metrics;

namespace DunckOps.Application.Common.Observability;

public class DunckOpsMetrics
{
    public const string MeterName = "DunckOps.Api";
    private readonly Meter _meter;

    // Counters
    public Counter<long> BackupsTotal { get; }
    public Counter<long> RestoresTotal { get; }
    public Counter<long> AlertsFiredTotal { get; }
    public Counter<long> BackupIntegrityChecksTotal { get; }
    public Counter<long> RestoreDrillsTotal { get; }

    // Histograms
    public Histogram<double> BackupDurationSeconds { get; }
    public Histogram<double> RestoreDurationSeconds { get; }
    public Histogram<double> MetricCollectionDurationSeconds { get; }

    public DunckOpsMetrics()
    {
        _meter = new Meter(MeterName, "1.0.0");

        BackupsTotal = _meter.CreateCounter<long>(
            "dunckops_backups_total",
            description: "Total de backups executados");

        RestoresTotal = _meter.CreateCounter<long>(
            "dunckops_restores_total",
            description: "Total de restaurações executadas");

        AlertsFiredTotal = _meter.CreateCounter<long>(
            "dunckops_alerts_fired_total",
            description: "Total de alertas disparados");

        BackupIntegrityChecksTotal = _meter.CreateCounter<long>(
            "dunckops_backup_integrity_checks_total",
            description: "Total de verificações de integridade de manifestos de backup");

        RestoreDrillsTotal = _meter.CreateCounter<long>(
            "dunckops_restore_drills_total",
            description: "Total de restore drills agendados");

        BackupDurationSeconds = _meter.CreateHistogram<double>(
            "dunckops_backup_duration_seconds",
            unit: "s",
            description: "Tempo gasto na execução de backups");

        RestoreDurationSeconds = _meter.CreateHistogram<double>(
            "dunckops_restore_duration_seconds",
            unit: "s",
            description: "Tempo gasto na restauração e validação de backups");

        MetricCollectionDurationSeconds = _meter.CreateHistogram<double>(
            "dunckops_metric_collection_duration_seconds",
            unit: "s",
            description: "Duração da coleta de métricas de banco de dados");
    }
}
