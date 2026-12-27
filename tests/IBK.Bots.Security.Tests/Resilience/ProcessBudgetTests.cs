using System.Diagnostics;
using IBK.Bots.Ai.Vision;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace IBK.Bots.Security.Tests.Resilience;

/// <summary>
/// Every external process runs on a budget (SECURITY §4, plan/24 §7): a tesseract that never answers is killed when the
/// page's budget runs out, the page is reported as an OCR timeout rather than hanging the pipeline, and nothing of the
/// process is left running afterwards. The hanging tool is a shell script, so the test needs a POSIX shell — on other
/// systems it says so and asserts nothing.
/// </summary>
public sealed class ProcessBudgetTests(ITestOutputHelper output)
{
    [Fact]
    public async Task AHangingTesseractIsKilledAtTheBudgetAndThePageFailsAsATimeoutAsync()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            output.WriteLine("the hanging tool is a shell script; the budget check did not run here.");
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "ibk-security-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string pidFile = Path.Combine(directory, "tesseract.pid");
        string script = Path.Combine(directory, "tesseract-that-hangs.sh");
        string photo = Path.Combine(directory, "page.jpg");
        await File.WriteAllBytesAsync(photo, new byte[1024]);
        // Writes its pid and becomes a sleep: what a tesseract stuck on a bad image looks like from outside.
        await File.WriteAllTextAsync(script, $"#!/bin/sh\necho $$ > \"{pidFile}\"\nexec sleep 300\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        VisionPipeline pipeline = Pipeline(new VisionOptions
        {
            WorkDirectory = Path.Combine(directory, "work"),
            TesseractPath = script,
            Preprocess = false, // no ImageMagick: the budget is spent on the OCR alone
            TimeoutSeconds = 2,
        });

        Stopwatch elapsed = Stopwatch.StartNew();
        try
        {
            using VisionResult result = await pipeline.AnalyseAsync(new VisionRequest(DocumentProfiles.Receipt, [photo], ModuleCodes.Expenses));
            elapsed.Stop();

            VisionPage page = Assert.Single(result.Pages);
            Assert.Equal(VisionCodes.OcrTimeout, page.FailureCode);
            Assert.False(page.IsUsable);
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(30), $"the pipeline took {elapsed.Elapsed} for a 2-second budget");

            // The process was killed, not abandoned.
            int pid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(await GoneAsync(pid), $"process {pid} (the hanging tesseract) is still running");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AProcessThatOverrunsItsTimeoutIsKilledWithItsChildrenAsync()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            output.WriteLine("the hanging tool is a shell script; the budget check did not run here.");
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "ibk-security-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string childPidFile = Path.Combine(directory, "child.pid");
        string script = Path.Combine(directory, "parent-with-child.sh");
        // A parent that starts a child of its own and waits for it — the shape of `claude`, which spawns helpers.
        await File.WriteAllTextAsync(script, $"#!/bin/sh\nsleep 300 &\necho $! > \"{childPidFile}\"\nwait\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);

        try
        {
            ProcessResult result = await runner.RunAsync(new ProcessRequest(script, [], TimeSpan.FromSeconds(1)), CancellationToken.None);

            Assert.True(result.TimedOut);
            Assert.False(result.Succeeded);
            int child = int.Parse((await File.ReadAllTextAsync(childPidFile)).Trim(), System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(await GoneAsync(child), $"the child process {child} outlived its parent's timeout");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// A budget that is already spent starts nothing: the pipeline hands the runner what is left of a page's budget,
    /// and until 2026-10-02 a zero or negative remainder started the process with no timeout at all and let it run
    /// as long as it liked.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ASpentBudgetStartsNoProcessAsync(int seconds)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            output.WriteLine("the tool is a shell script; the budget check did not run here.");
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "ibk-security-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string marker = Path.Combine(directory, "ran.txt");
        string script = Path.Combine(directory, "touch.sh");
        await File.WriteAllTextAsync(script, $"#!/bin/sh\necho ran > \"{marker}\"\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);

        try
        {
            ProcessResult result = await runner.RunAsync(new ProcessRequest(script, [], TimeSpan.FromSeconds(seconds)), CancellationToken.None);

            Assert.True(result.TimedOut);
            Assert.False(result.CouldNotStart);
            Assert.False(result.Succeeded);
            await Task.Delay(200);
            Assert.False(File.Exists(marker), "the process ran although its budget was spent");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Whether the process has exited (or is a zombie waiting to be reaped), polling for a few seconds.</summary>
    private static async Task<bool> GoneAsync(int pid)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            if (!IsRunning(pid))
            {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }

    private static bool IsRunning(int pid)
    {
        if (OperatingSystem.IsLinux())
        {
            string status = Path.Combine("/proc", pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "status");
            if (!File.Exists(status))
            {
                return false;
            }

            string? state = File.ReadLines(status).FirstOrDefault(static line => line.StartsWith("State:", StringComparison.Ordinal));
            return state is null || !state.Contains('Z', StringComparison.Ordinal);
        }

        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static VisionPipeline Pipeline(VisionOptions vision)
    {
        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);
        return new VisionPipeline(
            Options.Create(new AiOptions { Vision = vision }),
            new PhotoQualityGate(runner, NullLogger<PhotoQualityGate>.Instance),
            new ImagePreprocessor(runner, NullLogger<ImagePreprocessor>.Instance),
            new TesseractOcr(runner, NullLogger<TesseractOcr>.Instance),
            new NoJobs(),
            new NoIncidents(),
            new NoTimer(),
            new ThirtyMegapixels(),
            NullLogger<VisionPipeline>.Instance);
    }

    private sealed class NoJobs : IJobs
    {
        public Task<long> EnqueueAsync(NewJob job, CancellationToken cancellationToken = default) => Task.FromResult(1L);
    }

    private sealed class ThirtyMegapixels : ISettings
    {
        public T Resolve<T>(string key, long? userId = null, long? objectId = null) => (T)(object)(key == VisionPipeline.MaxMegapixelsSetting ? 30 : 0);

        public string? ResolveRaw(string key, long? userId = null, long? objectId = null) => Resolve<int>(key).ToString(System.Globalization.CultureInfo.InvariantCulture);

        public IReadOnlyList<SettingDescriptor> All() => [];

        public SettingDescriptor? Describe(string key) => null;
    }

    private sealed class NoIncidents : IIncidentService
    {
        public Task<Incident> RecordAsync(AppError failure, IncidentContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Incident("CO-TEST", 1, failure.Detail, failure.Level));

        public Task<Incident> RecordAsync(Exception exception, IncidentContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Incident("CO-TEST", 1, exception.Message, ErrorLevel.Error));

        public Task<IncidentRecord?> ResolveAsync(string code, CancellationToken cancellationToken = default) => Task.FromResult<IncidentRecord?>(null);
    }

    private sealed class NoTimer : IOperationTimer
    {
        public IDisposable Track(string operation) => new Nothing();

        public void Record(string operation, TimeSpan duration)
        {
        }

        public IReadOnlyList<OperationStatistics> Snapshot() => [];

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
