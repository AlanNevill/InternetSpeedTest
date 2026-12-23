# InternetSpeedTest

CLI application for automated internet speed testing. Runs every hour via Task Scheduler job.
Supports both Ookla Speedtest CLI and Cloudflare speed testing, with results stored in a database.

## Speed Test Providers

### Ookla Speedtest (Default)

Runs the official SPEEDTEST.EXE from Ookla and processes JSON output into database table.

- Uses global Ookla server network
- Requires speedtest.exe executable
- Stores actual Speedtest.net result URLs

### Cloudflare Speed Test

Advanced HTTP-based speed testing using Cloudflare's global CDN network with browser-level performance optimizations.

- **Parallel multi-connection testing** (default: 4 simultaneous connections)
- **HTTP/2 optimized** with connection pooling and reuse
- **Connection warmup phase** to overcome TCP slow-start effects
- **Streaming data transfer** for accurate throughput measurement
- **Time-based testing** (20-second duration) instead of fixed data sizes
- **Configurable parameters** for fine-tuning performance
- 5-ping latency measurement with jitter calculation
- No external executable required
- Stores "CloudFlare" as ResultUrl identifier

## Configuration

Configure speed test provider in `appsettings.json`:

```json
"SpeedTest": {
  "UseCloudflare": false,        // true = Cloudflare, false = Ookla
  "Executable": "speedtest.exe", // Ookla executable path
  "Arguments": "--accept-license --accept-gdpr --format=json",
  "Cloudflare": {
    "ParallelConnections": 4,     // Number of simultaneous connections
    "TestDurationSeconds": 20,   // Duration of each test phase
    "WarmupDurationSeconds": 2   // Connection warmup time
  }
}
```

## Performance Optimizations

The Cloudflare speed test implementation includes advanced optimizations to match browser-based test accuracy:

### HTTP Client Optimizations

- **HTTP/2 Preferred**: Uses HTTP/2 with fallback to HTTP/1.1
- **Connection Pooling**: Optimized connection reuse (5min lifetime, 2min idle timeout)
- **Parallel Connections**: Multiple simultaneous connections (configurable, default: 4)
- **Streaming Transfer**: Data flows without buffering entire responses
- **Compression Disabled**: Accurate speed measurement without encoding overhead
- **Proxy Bypass**: Direct connection to test servers

### Testing Methodology

- **Connection Warmup**: Pre-establishes connections to overcome TCP slow-start
- **Time-Based Testing**: Fixed duration (20s) vs. fixed data sizes for consistent measurement
- **Parallel Upload/Download**: Multiple streams maximize connection utilization
- **Independent Phases**: Download and upload are measured separately; a failure in one does not discard the other
- **Resilient Upload**: Each upload request has a 10s timeout and is retried (a connection gives up after 5
  consecutive failures); the phase is hard-stopped 3s after `TestDurationSeconds`, so one hung request cannot
  stretch the test and understate the speed
- **High-Resolution Timing**: Precise measurement excluding connection establishment overhead

### Configuration Tuning

Adjust parameters based on your connection characteristics:

- **More connections** (6-8) for very high-speed connections (>500 Mbps)
- **Longer test duration** (15-20s) for more stable results
- **Shorter warmup** (1s) for consistent low-latency connections

### Expected Performance Improvements

With these optimizations, Cloudflare speed tests should:

- **Match browser results**: Typically within 5-10% of web-based Cloudflare speed tests
- **Utilize full bandwidth**: Parallel connections maximize throughput
- **Provide consistent results**: Time-based testing reduces variability
- **Handle high-speed connections**: Optimized for gigabit+ connections

## Features

- **Dual Provider Support**: Choose between Ookla or Cloudflare testing
- **Browser-Level Accuracy**: Cloudflare tests match web-based results
- **Automated Scheduling**: Runs every hour via Windows Task Scheduler
- **Database Storage**: Results stored in the `InternetSpeedTest` SQL Server database with consistent schema
- **Per-Measurement Status**: Each run records whether its download and upload were good, so a failed
  measurement is excluded from the averages instead of being stored as a misleading low speed
- **Daily Email Reports**: Automated daily summary emails
- **Comprehensive Logging**: Serilog with file and console output
- **JSON Processing**: Robust deserialization with error handling
- **Configurable Performance**: Tunable parameters for optimal results

## Daily Reports

The daily job performs:

1. Internet speed summary for the previous day (aggregate stats)

The report is built by `Services/DailyReportBuilder` from the `vGigaClearByDay` view. Download and upload are
each averaged over their own good samples only. If any measurement failed that day, the report adds a
"Failed measurements (excluded from averages)" line with the download and upload counts.

The daily job runs once per local calendar day. If the daily tasks fail (e.g. database timeout), the
state is not saved so the next hourly run will automatically retry.

## Usage

### Manual Execution

```bash
# Run with default Ookla testing
dotnet run

# Run with optimized Cloudflare testing (set UseCloudflare: true in appsettings.json)
dotnet run
```

### Performance Tuning Examples

**High-Speed Connection (>500 Mbps)**:

```json
"Cloudflare": {
  "ParallelConnections": 6,
  "TestDurationSeconds": 15,
  "WarmupDurationSeconds": 3
}
```

**Stable/Consistent Connection**:

```json
"Cloudflare": {
  "ParallelConnections": 4,
  "TestDurationSeconds": 20,
  "WarmupDurationSeconds": 1
}
```

**Lower-Speed/Unstable Connection**:

```json
"Cloudflare": {
  "ParallelConnections": 2,
  "TestDurationSeconds": 12,
  "WarmupDurationSeconds": 3
}
```

### Scheduled Execution

The application is designed to run via Windows Task Scheduler every hour:

- Executable: `InternetSpeedTest.exe`
- Schedule: Hourly
- Working Directory: Application bin folder
- Logon: S4U (no stored password) — see [Post-Deployment Steps](#post-deployment-steps)

## Database Schema

Results are stored in the `dbo.InternetSpeed` table of the **`InternetSpeedTest`** database (moved out of
`pops` on 2026-11-07; the connection string is `ConnectionStrings:connLocal`):

| Column            | Type          | Description                                                       |
| ----------------- | ------------- | ----------------------------------------------------------------- |
| Id                | int, identity | Primary key                                                       |
| ResultDateTime    | datetime2     | Local timestamp of test                                           |
| DownLoadBandwidth | int           | Download speed (bytes/sec). NULL if the download failed           |
| UploadBandWidth   | int           | Upload speed (bytes/sec). NULL if the upload failed               |
| PingLatency       | real          | Average ping latency (ms)                                         |
| PingJitter        | real          | Ping jitter (ms)                                                  |
| PingHigh          | real          | Highest ping (ms)                                                 |
| PingLow           | real          | Lowest ping (ms)                                                  |
| ResultUrl         | varchar(2048) | Speedtest.net URL or Cloudflare description                       |
| ResultJson        | varchar(max)  | Complete JSON response                                            |
| DownloadOk        | bit, null     | 1 = download good, 0 = failed or under-read. NULL = legacy row    |
| UploadOk          | bit, null     | 1 = upload good, 0 = failed or under-read. NULL = legacy row      |
| UploadErrors      | int, null     | Failed upload requests during the test (including retried ones)   |
| DayNum, HourOfDay, SmallDate | computed | Derived from `ResultDateTime`; `SmallDate` is `yyyy-MM-dd`  |

A NULL `DownloadOk`/`UploadOk` is treated as good by the views, because older rows cannot be judged. Use
`UploadOk = 1` with a non-zero `UploadErrors` as an early warning that the upload endpoint is struggling.

Views:

| View              | Purpose                                                                                   |
| ----------------- | ----------------------------------------------------------------------------------------- |
| `vGigaClear`      | `InternetSpeed` rows with `Id > 46435` (the GigaClear line)                                |
| `vBT`             | `InternetSpeed` rows with `Id < 46436` (the earlier BT line); not used by the application  |
| `vGigaClearByDay` | Per-day count, average and standard deviation of download/upload Mbps over good samples, plus `NumDownFailed` and `NumUpFailed`. Read by the daily report |

## Provider history

- **2026-12-17 (1.0.18): switched from Cloudflare to Ookla** (first scheduled Ookla run 23:00), because
  Cloudflare upload results had become unreliable. Upload figures before and after are not like for like.
- **2026-12-21 (1.0.19): Ookla pinned to server 59923 (Connect Fibre)** via `SpeedTest:ServerId`, falling back to
  automatic selection if that run fails. Remove the setting to go back to automatic selection.
- **2026-12-23 (1.0.20): 120 s timeout on `speedtest.exe`** (`SpeedTest:TimeoutSeconds`), killing a hung test so it
  cannot block the hourly task.

## Logging

Logs are written to:

- **Console**: Real-time output during execution
- **File**: `C:\\Logs\\InternetSpeedTest\\InternetSpeedTest-{date}.log`
- **Retention**: 7 files, 4MB each, daily rotation

### Cloudflare Test Logging

Detailed logging includes:

- Configuration parameters (connections, duration, warmup time)
- Connection warmup progress and results
- Per-connection performance metrics during testing
- Aggregate results with breakdown by upload/download
- Connection failures and retry information
- Final speed calculations in both bytes/sec and Mbps

## Troubleshooting Speed Test Accuracy

### Cloudflare Results Lower Than Expected

If Cloudflare results are still lower than browser-based tests:

1. **Increase parallel connections**:
   
   - Try 6-8 connections for very fast connections (>500 Mbps)
   - Monitor logs for connection failures

2. **Extend test duration**:
   
   - Use 15-20 seconds for more stable measurements
   - Longer tests average out temporary fluctuations

3. **Check system resources**:
   
   - Ensure CPU isn't limiting (multiple parallel streams are CPU-intensive)
   - Close other network-intensive applications during testing

4. **Network configuration**:
   
   - Verify IPv6 connectivity (check logs for IP addresses used)
   - Test different times of day to rule out ISP throttling
   - Temporarily disable VPN/proxy if enabled

### Upload Test Errors (502 Bad Gateway / timeouts)

Cloudflare's upload endpoint (`/__up`) sometimes stalls or returns 502. Seen from 2026-11-03 and heavily on
2026-11-06 (15 of 24 runs). Before 1.0.12 a single stalled request stretched the upload to ~65s, and bytes
divided by that elapsed time was stored as a good, but falsely low, result.

Since 1.0.12:

- Log lines such as `Upload chunk timed out after 10s` or `... response.StatusCode: BadGateway` are
  warnings, and the request is retried.
- `Upload completed: ... (N request errors)` shows how many requests failed in that run, and the same count is
  stored in `UploadErrors`.
- A run is marked `UploadOk = 0` (speed stored as NULL) if a connection gave up after 5 consecutive failures
  or nothing uploaded at all (log: `Upload test FAILED`), or, since 1.0.16, if a connection stalled (log:
  `Upload test stalled`). A stall is a request taking 3s or more, or still hanging at the hard stop.
- Since 1.0.16 download is judged the same way (`DownloadOk = 0`): a read taking 3s or more, a stream still
  hanging at the hard stop, or a stream that breaks off.
- The discarded figure is still in `ResultJson`.
- Since 1.0.17 every stall is explained in the log, so `Upload test stalled (0 request errors)` always has a
  cause above it: `Upload request took 4.2s (threshold 3s) for ConnectionId: 2 ... test at 11.0s` (a slow request
  that did succeed), `Upload chunk timed out after 10s`, `... was still stalled at the hard stop`, or for
  download `Download stream N stalled: longest wait 4.2s ... test at 11.0s`.
- A normal run is about 20-23s for the upload. Anything much longer in the logs predates the fix.

Rows before 2026-11-07 that were hit by the stall are not flagged, except those on 2026-11-07 that were
identified from the logs and flagged by hand.

### Ookla vs Cloudflare Differences

- **Ookla**: Tests against ISP-optimized servers, may show higher speeds
- **Cloudflare**: Tests against global CDN, more representative of real-world performance
- **Different methodologies**: Each provider uses different testing algorithms

## Build and Deploy

### Single file deployment (preferred)

Produces one self-contained `InternetSpeedTest.exe` with the .NET runtime bundled in, so the target
machine needs no .NET installation. This mirrors the flow used by the PcMaintenance project.

Run from the repository root:

```powershell
dotnet publish C:\Repos\InternetSpeedTest\InternetSpeedTest.csproj `
  --configuration Release `
  --runtime win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  --output C:\ScheduledTasks\InternetSpeedTest
```

The scheduled task points at `C:\ScheduledTasks\InternetSpeedTest\InternetSpeedTest.exe`, with its
**Start in** set to that same folder.

> **This publishes directly over the live deployment.** The task runs hourly, so a run that starts
> mid-publish holds a lock on the exe and the publish fails part-way. Disable the `InternetSpeedTest`
> task (or publish just after an hourly run has finished) and re-enable it afterwards.

> **Switching from a framework-dependent publish leaves the old files behind.** `dotnet publish` adds and
> overwrites but never deletes, so `InternetSpeedTest.dll`, `InternetSpeedTest.deps.json`,
> `InternetSpeedTest.runtimeconfig.json` and every dependency DLL stay in the folder beside the new
> self-contained exe. They are inert, but they make it impossible to tell which build is actually
> running. Clear the folder for the first single-file deploy — **but keep `daily-state.json`** (see
> below), or copy it back afterwards.

`appsettings.json` is **not** bundled into the exe — it is copied beside it (`CopyToOutputDirectory`), so
it stays editable on the target machine.

`daily-state.json` is the only thing preventing 24 daily report emails a day, and it lives in this same
folder (`DailyRun:StatePath`). A normal publish leaves it untouched, which is what you want. **Deleting
it — or deleting the whole folder — makes the next hourly run believe the daily report has not gone out
yet, and send yesterday's report a second time.**

> **Three things in the code exist solely to make this mode work — do not undo them.** Each is a
> single-file-only failure that a framework-dependent publish never exhibits:
>
> 1. **`Environment.ProcessPath`, not `Assembly.Location`, for the build-date banner** (`Program.cs`).
>    `Assembly.Location` returns an empty string inside a single-file bundle, so
>    `File.GetLastWriteTime` would throw `ArgumentException` on every run — caught by the top-level
>    handler, logged as Fatal and rethrown. Anything else that needs the app folder uses
>    `AppContext.BaseDirectory` for the same reason; the IL3000 analyzer flags any regression here, but
>    only during a single-file publish.
> 2. **Serilog sink assemblies are named explicitly** via `ConfigurationReaderOptions` in `Program.cs`.
>    `ReadFrom.Configuration` otherwise discovers `Console` and `File` through `DependencyContext`,
>    which does not exist in a single-file bundle, and startup dies with *"No Serilog:Using
>    configuration section is defined and no Serilog assemblies were found"*. **Adding a sink package
>    means adding its assembly there too.**
> 3. **The content root is pinned to `AppContext.BaseDirectory`** (`.UseContentRoot(...)`), so
>    `CreateDefaultBuilder` finds `appsettings.json` whatever the working directory — a scheduled task
>    with no "Start in" would otherwise load none of it. Do not "fix" this by re-adding the JSON file in
>    `ConfigureAppConfiguration`: that lands after the environment-variable and command-line providers
>    and would silently override both.

### Framework-dependent publish

Smaller output, but the .NET 11 runtime must be installed on the target machine.

```powershell
# Build in Release configuration
dotnet build -c Release

# Publish to deployment folder
dotnet publish InternetSpeedTest.csproj -c Release -o C:\ScheduledTasks\InternetSpeedTest
```

`dotnet publish` includes an implicit `dotnet build -c Release` unless `--no-build` is specified.

The application is deployed to: `C:\ScheduledTasks\InternetSpeedTest`

> **Note**: Use `File.GetLastWriteTime()` (not `GetCreationTime()`) to report build date in logs —
> Windows preserves the original creation timestamp when overwriting files on publish. See the
> single-file caveat above: `Assembly.Location` is unusable in that mode.

### Post-Deployment Steps

1. **Configure Task Scheduler**:
   
   - Create a scheduled task to run `InternetSpeedTest.exe` hourly
   - Set working directory to: `C:\ScheduledTasks\InternetSpeedTest`
   - Run with appropriate user privileges
   - **Use an S4U logon, not a stored password.** A task registered with a stored password
     (LogonType Password) stops working the moment that password changes or goes away — for example
     when a Microsoft account is switched to passwordless, which is what stopped this task on
     2026-10-13. The failure is silent: Task Scheduler logs event 104 (`0x8007052E`) and the exe never
     starts, so the application logs just end. S4U stores no secret. It is sufficient here because the
     app only needs local SQL Server with Integrated Security and outbound internet; an S4U token cannot
     authenticate to remote network resources.

   The live task (`Internet speed test`) is configured as follows. Run this in an **elevated** PowerShell
   (changing a task's principal fails with "Access is denied" otherwise):

   ```powershell
   $action    = New-ScheduledTaskAction -Execute 'C:\ScheduledTasks\InternetSpeedTest\InternetSpeedTest.exe' `
                  -WorkingDirectory 'C:\ScheduledTasks\InternetSpeedTest'
   $trigger   = New-ScheduledTaskTrigger -Once -At '16:00' -RepetitionInterval (New-TimeSpan -Hours 1)
   $principal = New-ScheduledTaskPrincipal -UserId "$env:COMPUTERNAME\$env:USERNAME" -LogonType S4U -RunLevel Highest
   $settings  = New-ScheduledTaskSettingsSet -StartWhenAvailable -MultipleInstances IgnoreNew `
                  -ExecutionTimeLimit (New-TimeSpan -Hours 72)
   Register-ScheduledTask -TaskName 'Internet speed test' -Action $action -Trigger $trigger `
                  -Principal $principal -Settings $settings
   ```

   To fix an existing task whose logon has broken, change only the principal:

   ```powershell
   $p = New-ScheduledTaskPrincipal -UserId 'BEELINK-1\alann' -LogonType S4U -RunLevel Highest
   Set-ScheduledTask -TaskName 'Internet speed test' -Principal $p
   ```

   **If runs stop appearing in the logs**, check Task Scheduler before the app:
   `Get-ScheduledTaskInfo 'Internet speed test'` (`LastRunTime`, `NumberOfMissedRuns`) and the
   `Microsoft-Windows-TaskScheduler/Operational` event log (events 101 and 104 for this task).

2. **Verify Configuration**:
   
   - Ensure `appsettings.json` has correct database connection strings: `connLocal` must point at the
     `InternetSpeedTest` database, and `Emailer` at the shared mail queue
   - Configure speed test provider (Ookla or Cloudflare)
   - Set up email settings for daily reports

3. **Test Deployment**:
   
   ```powershell
   # Test manual execution
   C:\ScheduledTasks\InternetSpeedTest\InternetSpeedTest.exe
   ```

## Dependencies

- **.NET 11.0**: Runtime environment
- **SQL Server**: Database storage (LocalDB supported)
- **System.Security.Cryptography.Pkcs 11.0.0**: Direct reference that overrides the vulnerable 9.0.11 pulled
  in by `Microsoft.Data.SqlClient` 6.1.4 (CVE-2026-84008, CVE-2026-70162); remove once SqlClient requires
  10.0.13 or later
- **HtmlAgilityPack**: Used only by `DailyReportBuilder` to produce the plain-text email body
- **Ookla Speedtest CLI**: Optional, for Ookla testing
- **Internet Connection**: Required for both test providers
