using InternetSpeedTest.DataModels;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace InternetSpeedTest.Services;

internal sealed class InternetSpeedTestService(
    IDbContextFactory<PopsContext> popsContextFactory,
    ILogger<InternetSpeedTestService> logger,
    IConfiguration configuration,
    CloudflareSpeedTestService cloudflareService,
    EmailerUtility.EmailerClient _emailerClient,
    TimeProvider timeProvider)
    : IInternetSpeedTestService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly string _dailyStatePath = ResolveDailyStatePath( configuration );

    public async Task<string> RunAsync(CancellationToken cancellationToken = default)
    {
        using var _ = HelperLib.BeginMethodScope();

        // Check if we should use Cloudflare instead of Ookla
        var useCloudflare = configuration.GetValue<bool>( "SpeedTest:UseCloudflare", false );

        // Results saved to disk by earlier runs whose database write failed.
        await ReplayPendingAsync( cancellationToken );

        string output;
        if ( useCloudflare )
        {
            logger.LogInformation( "Running Cloudflare speed test" );
            var cloudflareResult = await cloudflareService.RunSpeedTestAsync( cancellationToken );
            output = cloudflareResult.ToOoklaCompatibleJson();
        }
        else
        {
            try
            {
                output = await RunOoklaAsync( cancellationToken );
            }
            catch ( Exception ex ) when ( !cancellationToken.IsCancellationRequested )
            {
                // Nothing to store, but the daily report check that follows must still run.
                logger.LogError( ex, "Speed test failed; no result recorded for this run" );
                return string.Empty;
            }
        }

        try
        {
            await PersistAsync( output, cancellationToken );
        }
        catch ( Exception ex ) when ( !cancellationToken.IsCancellationRequested )
        {
            // The measurement is good; keep it for the next run rather than losing it and crashing.
            logger.LogError( ex, "Could not save the result to the database; keeping it for the next run" );
            await SavePendingAsync( output );
        }

        return output;
    }

    private string PendingDirectory => Path.Combine( Path.GetDirectoryName( _dailyStatePath ) ?? AppContext.BaseDirectory, "pending" );

    private async Task SavePendingAsync(string json)
    {
        try
        {
            Directory.CreateDirectory( PendingDirectory );
            var path = Path.Combine( PendingDirectory, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}.json" );
            await File.WriteAllTextAsync( path, json );
            logger.LogWarning( "Result saved to {Path} and will be stored by a later run", path );
        }
        catch ( Exception ex )
        {
            logger.LogError( ex, "Could not save the result to disk either; this run's result is lost" );
        }
    }

    /// <summary>
    /// Store results left in the pending folder, oldest first. Stops at the first failure (the database is
    /// probably still down) and leaves the remaining files for the next run.
    /// </summary>
    private async Task ReplayPendingAsync(CancellationToken ct)
    {
        string[] files;
        try
        {
            if ( !Directory.Exists( PendingDirectory ) ) return;
            files = Directory.GetFiles( PendingDirectory, "*.json" );
        }
        catch ( Exception ex )
        {
            logger.LogWarning( ex, "Could not list pending results" );
            return;
        }

        Array.Sort( files, StringComparer.Ordinal );
        foreach ( var file in files )
        {
            try
            {
                var json = await File.ReadAllTextAsync( file, ct );
                await PersistAsync( json, ct );
                File.Delete( file );
                logger.LogInformation( "Stored pending result {File}", Path.GetFileName( file ) );
            }
            catch ( Exception ex ) when ( !ct.IsCancellationRequested )
            {
                logger.LogWarning( ex, "Could not store pending result {File}; leaving it and the rest for the next run", Path.GetFileName( file ) );
                return;
            }
        }
    }

    /// <summary>
    /// Run speedtest.exe against the configured server, falling back to its automatic choice if that fails.
    /// </summary>
    private async Task<string> RunOoklaAsync(CancellationToken cancellationToken)
    {
        // Resolve command and args from configuration with sane defaults
        var exe = configuration["SpeedTest:Executable"] ?? "speedtest.exe";
        var args = configuration["SpeedTest:Arguments"] ?? "--accept-license --accept-gdpr --format=json";
        var serverId = configuration.GetValue<int?>( "SpeedTest:ServerId" );
        var timeout = TimeSpan.FromSeconds( configuration.GetValue( "SpeedTest:TimeoutSeconds", 120 ) );

        if ( serverId is not null )
        {
            var pinnedArgs = $"{args} --server-id={serverId}";
            logger.LogInformation( "Running speed test: {Exe} {Args}", exe, pinnedArgs );
            try
            {
                return await RunProcessAsync( exe, pinnedArgs, timeout, cancellationToken );
            }
            catch ( InvalidOperationException ex )
            {
                logger.LogWarning( "Speed test against server {ServerId} failed; retrying with automatic server selection. {Reason}",
                    serverId, ex.Message );
            }
        }

        logger.LogInformation( "Running speed test: {Exe} {Args}", exe, args );
        return await RunProcessAsync( exe, args, timeout, cancellationToken );
    }

    public async Task<bool> RunDailyIfNeededAsync(CancellationToken cancellationToken = default)
    {
        using var _ = HelperLib.BeginMethodScope();

        // Check if already run today - compare in local time so midnight-local runs
        // (which are still the previous UTC date) correctly start a new day.
        var today = timeProvider.GetLocalNow().Date;
        DailyState state;

        try
        {
            state = await LoadDailyStateAsync( cancellationToken ) ?? new DailyState();
        }
        catch ( Exception ex )
        {
            logger.LogWarning( ex, "Failed to load daily state; proceeding as if never run." );
            state = new DailyState();
        }

        if ( state.LastDailyRunUtc?.ToLocalTime().Date == today )
        {
            // Already ran today
            logger.LogInformation( "Daily tasks have already been run today." );

            return false;
        }

        // Perform daily tasks; if they fail, do NOT save state so the next run retries.
        // The error is already logged inside DoDailyTasksAsync.
        try
        {
            await DoDailyTasksAsync( cancellationToken );
        }
        catch
        {
            return false;
        }

        // Update state and persist to json file
        state.LastDailyRunUtc = timeProvider.GetUtcNow().DateTime;
        try
        {
            await SaveDailyStateAsync( state, cancellationToken );
        }
        catch ( Exception ex )
        {
            logger.LogWarning( ex, "Failed to persist daily state to {Path}.", _dailyStatePath );
        }

        return true;
    }

    /// <summary>
    /// Run a process to completion. One that outlives <paramref name="timeout"/> is killed with its children and
    /// reported as a failure: a hung speedtest.exe would otherwise hold the scheduled task, which ignores new
    /// instances while one is running, and silently stop every later hourly run.
    /// </summary>
    private static async Task<string> RunProcessAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource( cancellationToken );
        timeoutCts.CancelAfter( timeout );
        var ct = timeoutCts.Token;

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = AppContext.BaseDirectory,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            },
            EnableRaisingEvents = true
        };

        if ( !process.Start() )
        {
            throw new InvalidOperationException( $"Failed to start process: {fileName}" );
        }

        var stdOutTask = process.StandardOutput.ReadToEndAsync( ct );
        var stdErrTask = process.StandardError.ReadToEndAsync( ct );

        using var reg = ct.Register( () =>
        {
            try { if ( !process.HasExited ) process.Kill( true ); } catch { /* ignored */ }
        } );

        string stdOut, stdErr;
        try
        {
            await process.WaitForExitAsync( ct );

            stdOut = await stdOutTask;
            stdErr = await stdErrTask;
        }
        catch ( OperationCanceledException ) when ( !cancellationToken.IsCancellationRequested )
        {
            // Our own timeout, not a shutdown request. The registration above has already killed the process.
            throw new InvalidOperationException( $"Speed test timed out after {timeout.TotalSeconds:F0}s and was killed" );
        }

        // Check exit code and return stdOut or throw
        return process.ExitCode != 0
            ? throw new InvalidOperationException( $"Speed test failed. ExitCode={process.ExitCode}, StdErr={stdErr}" )
            : stdOut;
    }

    /// <summary>
    /// Write the speed test result to the database
    /// </summary>
    /// <param name="json"></param>
    /// <param name="ct"></param>
    /// <returns></returns>
    private async Task PersistAsync(string json, CancellationToken ct)
    {
        if ( string.IsNullOrWhiteSpace( json ) )
        {
            logger.LogError( "Speed test produced empty output" );
            return;
        }

        InternetSpeedJSON.Root? root;
        try
        {
            root = JsonSerializer.Deserialize<InternetSpeedJSON.Root>( json, JsonOptions );
        }
        catch ( JsonException ex )
        {
            logger.LogError( ex, "Invalid JSON from speed test" );
            return;
        }

        if ( root is null )
        {
            logger.LogError( "Deserialized result is null" );
            return;
        }

        var record = new InternetSpeed
        {
            ResultUrl = root.Result.Url,
            // A failed measurement stores NULL, not a misleading 0 or a partial figure.
            DownLoadBandwidth = root.Status is { DownloadOk: false } ? null : root.Download.Bandwidth,
            UploadBandWidth = root.Status is { UploadOk: false } ? null : root.Upload.Bandwidth,
            DownloadOk = root.Status?.DownloadOk,
            UploadOk = root.Status?.UploadOk,
            UploadErrors = root.Status?.UploadErrors,
            ResultDateTime = root.Timestamp.ToLocalTime(),
            PingJitter = root.Ping.Jitter,
            PingLatency = root.Ping.Latency,
            PingHigh = root.Ping.High,
            PingLow = root.Ping.Low,
            ResultJson = json
        };

        await using var db = await popsContextFactory.CreateDbContextAsync( ct );
        await db.internetSpeed.AddAsync( record, ct );
        await db.SaveChangesAsync( ct );

        // Bandwidth is bytes per second. Ookla output is logged nowhere else.
        logger.LogInformation( "Saved result: download {Download:F1} Mbps, upload {Upload:F1} Mbps, ping {Ping:F1} ms, server {Server}",
            record.DownLoadBandwidth * 8 / 1e6, record.UploadBandWidth * 8 / 1e6, record.PingLatency, root.Server.Name );
    }

    private static string ResolveDailyStatePath(IConfiguration configuration)
    {
        var overridePath = configuration["DailyRun:StatePath"];
        if ( !string.IsNullOrWhiteSpace( overridePath ) )
        {
            return overridePath!;
        }

        var programData = Environment.GetFolderPath( Environment.SpecialFolder.CommonApplicationData );
        var dir = Path.Combine( programData, "InternetSpeedTest" );
        try
        {
            Directory.CreateDirectory( dir );
        }
        catch
        {
            // Fall back to base directory if ProgramData is not writable
            dir = AppContext.BaseDirectory;
        }

        return Path.Combine( dir, "state.json" );
    }

    private sealed class DailyState
    {
        public DateTime? LastDailyRunUtc { get; set; }
    }

    private async Task<DailyState?> LoadDailyStateAsync(CancellationToken ct)
    {
        using var _ = HelperLib.BeginMethodScopeLocal( nameof( HelperLib ) );

        if ( !File.Exists( _dailyStatePath ) )
        {
            logger.LogError( "Daily state file does not exist at {Path}", _dailyStatePath );
            return null;
        }

        await using var fs = new FileStream( _dailyStatePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous );
        return await JsonSerializer.DeserializeAsync<DailyState>( fs, cancellationToken: ct );
    }

    private async Task SaveDailyStateAsync(DailyState state, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName( _dailyStatePath );
        if ( !string.IsNullOrEmpty( dir ) )
        {
            Directory.CreateDirectory( dir );
        }

        await using var fs = new FileStream( _dailyStatePath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous );
        await JsonSerializer.SerializeAsync( fs, state, cancellationToken: ct );
    }

    /// <summary>
    /// Do the daily tasks. 
    /// </summary>
    /// <param name="ct"></param>
    /// <returns></returns>
    private async Task DoDailyTasksAsync(CancellationToken ct)
    {
        using var _ = HelperLib.BeginMethodScope();

        // get yesterday's date using local time so it aligns with the scheduler's day boundary
        var yesterday = timeProvider.GetLocalNow().Date.AddDays( -1 );

        logger.LogInformation( "Performing daily tasks for {Date}", yesterday.ToString( "yyyy-MM-dd" ) );

        try
        {
            // Summarise results for yesterday and email
            var result = await SummariseResultsYesterday( yesterday, ct );

            // any more daily tasks can be added here

            logger.LogInformation( "Daily tasks completed at {UtcNow} UTC, EmailMessageId: {result}", timeProvider.GetUtcNow(), result );
        }
        catch ( Exception ex )
        {
            logger.LogError( ex, "Daily tasks failed for {Date}", yesterday.ToString( "yyyy-MM-dd" ) );
            throw; // re-throw so RunDailyIfNeededAsync does not save state — allows retry next run
        }
    }

    private async Task<long> SummariseResultsYesterday(DateTime yesterday, CancellationToken ct)
    {
        // get yesterday's summary from the database view
        await using var popsDb = popsContextFactory.CreateDbContext();
        var vGigaClear4day = await popsDb.VGigaClearByDays
            .AsNoTracking()
            .FirstOrDefaultAsync( v => v.SmallDate == yesterday.ToString( "yyyy-MM-dd" ), ct );

        // format the email body as HTML
        string formattedEmail = DailyReportBuilder.FormatHtml( vGigaClear4day, yesterday );

        return await _emailerClient.EnqueueAsync(
            toAddress: "alannevill@gmail.com",
            subject: $"Daily Internet Speed Test Report for {yesterday:yyyy-MM-dd}",
            bodyHtml: formattedEmail,
            bodyText: DailyReportBuilder.ToPlainText( formattedEmail ),
            priority: 1,
           null,
           null,
           null,
           fromAddress: "NoReply@InternetSpeedTest.local",
           sourceServer: Environment.MachineName
        );
    }

}