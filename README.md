# ClearRAM Pro

Utilitário desktop de alta performance para Windows 10/11 (.NET 8 + WPF + Win32 P/Invoke) focado em **otimização inteligente de memória RAM em tempo real**, sem encerrar nenhum aplicativo em uso.

Opera em dois modos a partir do mesmo executável (`ClearRAM.exe`):

1. **Modo GUI Premium:** Dark Mode nativo com suporte automático a **Mica** (Windows 11 22H2+), cantos arredondados, medidor circular animado, histórico de uso em tempo real, lista de processos com proteção por 1 clique, auto-limpeza inteligente e ícone dinâmico na bandeja do sistema (System Tray).
2. **Modo CLI / Silent (Headless):** Execução sem abrir janela, com saída estruturada em **JSON** e `ExitCode` determinístico — pronto para **Power Automate Desktop**, **Agendador de Tarefas** e scripts PowerShell.

---

## Como funciona a otimização (sem fechar apps)

O motor ([MemoryEngine.cs](ClearRAMPro/Core/MemoryEngine.cs)) executa até 5 estágios seguros via Win32/NT APIs:

| Estágio | API | Requer Admin? | Efeito |
| :--- | :--- | :---: | :--- |
| 1. Working Sets | `psapi!EmptyWorkingSet` | Não* | Move páginas ociosas para Standby/Modified respeitando o `ProcessFilter`. |
| 2. Cache de arquivos | `kernel32!SetSystemFileCacheSize` | Sim | Esvazia o working set do cache de arquivos do sistema (`SeIncreaseQuotaPrivilege`). |
| 3. Modified Page List | `ntdll!NtSetSystemInformation` (cmd 3) | Sim | Grava páginas modificadas para o pagefile (`SeProfileSingleProcessPrivilege`). |
| 4. Standby List | `ntdll!NtSetSystemInformation` (cmd 4 / 5) | Sim | Libera páginas em Standby (todas ou só baixa prioridade) para Free/Zero. |
| 5. Memory Combining | `ntdll!NtSetSystemInformation` (class 130) | Sim | Deduplica páginas físicas idênticas (ativo apenas no modo **Agressivo**). |

*\*Sem elevação, apenas processos do usuário atual são compactados.*

### Proteção inteligente (`ProcessFilter`)
Nenhum processo é finalizado. Antes de compactar qualquer working set, o filtro protege automaticamente:
- Processos críticos do Windows (`System`, `dwm`, `audiodg`, `csrss`, `lsass`, Defender, `vmmem`/WSL2, etc.).
- Whitelist personalizada do usuário (`%AppData%\ClearRAMPro\config.json`).
- Aplicativo em primeiro plano (inclusive apps UWP/WinUI hospedados pelo `ApplicationFrameHost`).
- No modo **Seguro**, qualquer processo com janela visível na área de trabalho.

---

## Estrutura do projeto

```text
/ClearRAMPro
├── ClearRAMPro.csproj              # .NET 8, WPF + NotifyIcon, Single-File win-x64
├── app.manifest                    # Manifest com requireAdministrator (UAC automático)
├── App.xaml / App.xaml.cs          # Roteador GUI vs CLI + instância única
├── /Assets/app.ico                 # Ícone multi-resolução (16..256 px)
├── /Core
│   ├── Win32Native.cs              # Declarações P/Invoke (kernel32, psapi, ntdll, advapi32, user32, dwmapi)
│   ├── PrivilegeManager.cs         # Elevação UAC e AdjustTokenPrivileges
│   ├── MemoryEngine.cs             # Telemetria detalhada e pipeline de limpeza
│   └── ProcessFilter.cs            # Proteção de processos críticos, foco, janelas e whitelist
├── /Models
│   ├── MemorySnapshot.cs           # Métricas (Total, Em Uso, Disponível, Standby, Modified, Commit)
│   ├── ProcessMemoryInfo.cs        # Consumo agrupado por aplicativo
│   ├── CleanModels.cs              # Modos (Safe / Balanced / Aggressive), opções e resultado
│   └── AppConfig.cs                # Schema persistido em %AppData%\ClearRAMPro\config.json
├── /Services
│   ├── CliRunner.cs                # Parser CLI, saída JSON e códigos de saída
│   ├── TrayService.cs              # System Tray com ícone dinâmico e menu escuro
│   ├── ConfigService.cs            # Persistência atômica de config.json
│   ├── StartupManager.cs           # Inicialização (Task Scheduler elevado ou HKCU Run)
│   └── Logger.cs                   # Log rotativo em %AppData%\ClearRAMPro\logs\clearram.log
├── /Helpers
│   ├── ByteFormatter.cs            # Formatação amigável (MB/GB)
│   └── HealthPalette.cs            # Gradiente de saúde (esmeralda → âmbar → vermelho)
├── /ViewModels
│   ├── Infrastructure.cs           # ObservableObject, RelayCommand, AsyncRelayCommand
│   └── MainViewModel.cs            # Estado reativo, timers, histórico e auto-limpeza
├── /Themes/Theme.xaml              # Design system Dark Mode + estilos customizados
└── /Views
    ├── MainWindow.xaml / .cs       # Dashboard principal, Processos e Ajustes
    ├── WindowEffects.cs            # DWM Dark Mode, cantos arredondados e Mica
    ├── Converters.cs               # ValueConverters WPF
    └── /Controls
        ├── CircularGauge.cs        # Medidor circular animado de 270°
        └── Sparkline.cs            # Gráfico de área em tempo real com linha de threshold
```

---

## Compilação (Build)

Pré-requisito: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) no Windows.

```powershell
# Compila o executável único autocontido em .\dist\ClearRAM.exe
.\publish.ps1

# Opcional: versão leve (requer .NET 8 Desktop Runtime instalado na máquina)
.\publish.ps1 -FrameworkDependent
```

---

## Uso via Linha de Comando (CLI / Automação)

```powershell
# Otimização silenciosa com saída JSON em uma linha (ideal para Power Automate)
ClearRAM.exe --clean --silent --json

# Otimização condicional: só limpa se o uso de RAM for >= 80%
ClearRAM.exe --clean --mode aggressive --threshold 80 --silent --json

# Proteger processos extras nesta execução
ClearRAM.exe --clean --whitelist "obs64,premiere,sqlservr" --json

# Consultar status atual da memória
ClearRAM.exe --status --json --pretty

# Top 10 aplicativos por uso de RAM
ClearRAM.exe --top 10 --json
```

### Códigos de saída (`ExitCode`)

| Código | Significado |
| :---: | :--- |
| `0` | Sucesso (inclui `action: "skipped"` quando uso está abaixo de `--threshold`). |
| `1` | Concluído com avisos (ex.: executado sem administrador — Standby List não limpa). |
| `2` | Argumentos inválidos. |
| `3` | Erro fatal inesperado. |

### Exemplo de saída JSON (`--clean --silent --json`)

```json
{
  "success": true,
  "exitCode": 0,
  "action": "clean",
  "mode": "balanced",
  "elevated": true,
  "timestamp": "2026-12-30T13:00:00Z",
  "durationMs": 412,
  "freedMB": 2840,
  "workingSetReleasedMB": 1620,
  "processes": { "trimmed": 94, "protected": 18, "failed": 4, "skippedSmall": 42 },
  "before": { "totalMB": 16384, "usedMB": 12900, "availableMB": 3484, "loadPercent": 78.7 },
  "after": { "totalMB": 16384, "usedMB": 10060, "availableMB": 6324, "loadPercent": 61.4 },
  "operations": [
    { "id": "workingSets", "success": true, "detail": "94 compactados, 18 protegidos, 4 sem acesso" },
    { "id": "fileCache", "success": true, "detail": "Cache de arquivos esvaziado" },
    { "id": "modifiedList", "success": true, "detail": "Concluído" },
    { "id": "standbyList", "success": true, "detail": "Concluído" }
  ],
  "warnings": []
}
```

### Integração com Power Automate Desktop
1. Adicione a ação **Executar aplicativo** (ou **Executar comando DOS**):
   - **Comando:** `"C:\Caminho\ClearRAM.exe" --clean --silent --json --threshold 80`
   - Capture a saída padrão na variável `%ClearRamOutput%` e o código de saída em `%ExitCode%`.
2. Adicione **Converter JSON em objeto personalizado** usando `%ClearRamOutput%` → `%Resultado%`.
3. Acesse diretamente `%Resultado['freedMB']%`, `%Resultado['after']['loadPercent']%` ou `%Resultado['action']%`.

> **Dica:** Para limpeza completa (incluindo Standby List) sem prompt UAC, agende uma tarefa no **Agendador de Tarefas do Windows** com a opção **"Executar com privilégios mais altos"** marcada e dispare-a via `schtasks /Run /TN "SuaTarefa"`, ou execute o Power Automate Desktop como administrador.
