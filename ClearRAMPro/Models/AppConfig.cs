using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace ClearRAMPro.Models;

/// <summary>Configurações do usuário persistidas em %AppData%\ClearRAMPro\config.json.</summary>
public sealed class AppConfig
{
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Modo usado pela GUI, auto-limpeza e CLI (quando --mode não é informado).</summary>
    public CleanMode Mode { get; set; } = CleanMode.Balanced;

    public bool AutoCleanEnabled { get; set; }

    /// <summary>Percentual de uso de RAM que dispara a auto-limpeza (50–95).</summary>
    public int AutoCleanThreshold { get; set; } = 85;

    /// <summary>Intervalo mínimo entre auto-limpezas, em minutos (1–120).</summary>
    public int AutoCleanCooldownMinutes { get; set; } = 10;

    public bool ProtectForegroundApp { get; set; } = true;

    /// <summary>Nomes de processos (sem .exe) que nunca serão compactados.</summary>
    public List<string> Whitelist { get; set; } = new();

    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;

    /// <summary>Intervalo de atualização do painel em ms (500–5000).</summary>
    public int RefreshIntervalMs { get; set; } = 1000;

    [JsonIgnore]
    public TimeSpan AutoCleanCooldown => TimeSpan.FromMinutes(AutoCleanCooldownMinutes);

    /// <summary>Corrige valores fora da faixa (arquivo editado manualmente).</summary>
    public void Normalize(Func<string?, string> nameNormalizer)
    {
        if (!Enum.IsDefined(Mode))
            Mode = CleanMode.Balanced;

        AutoCleanThreshold = Math.Clamp(AutoCleanThreshold, 50, 95);
        AutoCleanCooldownMinutes = Math.Clamp(AutoCleanCooldownMinutes, 1, 120);
        RefreshIntervalMs = Math.Clamp(RefreshIntervalMs, 500, 5000);

        Whitelist = (Whitelist ?? new List<string>())
            .Select(nameNormalizer)
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
