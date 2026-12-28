// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Lunet.Core;
using Lunet.Tests.Infrastructure;
using Lunet.Watcher;
using Zio;
using Zio.FileSystems;

namespace Lunet.Tests.Watcher;

public class TestWatcherModule
{
    [Test]
    public async Task TestBuildCommandRunnerSetsEnvironmentAndSingleThreadedOptions()
    {
        using var context = new SiteTestContext();
        var siteRunner = new SiteRunner(context.Configuration);
        siteRunner.CommandRunners.Clear();
        var buildRunner = new CapturingBuildCommandRunner
        {
            Watch = false,
            SingleThreaded = true,
            Development = true,
            ResultToReturn = RunnerResult.Exit
        };
        siteRunner.CommandRunners.Add(buildRunner);

        var result = await siteRunner.RunAsync();

        Assert.AreEqual(0, result);
        Assert.AreEqual("dev", buildRunner.CapturedEnvironment);
        Assert.IsTrue(buildRunner.CapturedSingleThreaded);
        Assert.IsTrue(siteRunner.Config.SingleThreaded);
    }

    [Test]
    public async Task TestBuildCommandRunnerFailsWhenSiteIsNotInitialized()
    {
        using var context = new SiteTestContext();
        var siteRunner = new SiteRunner(context.Configuration);
        var buildRunner = new BuildCommandRunner();

        var result = await buildRunner.RunAsync(siteRunner, CancellationToken.None);

        Assert.AreEqual(RunnerResult.ExitWithError, result);
    }

    [Test]
    public async Task TestSiteWatcherRunAsyncReturnsContinueWhenBatchExists()
    {
        using var context = new SiteTestContext();
        var siteRunner = new SiteRunner(context.Configuration);
        SetCurrentSite(siteRunner, context.Site);
        var watcherService = new SiteWatcherService(context.Configuration);
        siteRunner.RegisterService(watcherService);
        watcherService.FileSystemEvents.Add(new FileSystemEventBatchArgs());

        var result = await SiteWatcherService.RunAsync(siteRunner, CancellationToken.None);

        Assert.AreEqual(RunnerResult.Continue, result);
        watcherService.Dispose();
    }

    [Test]
    public async Task TestSiteWatcherRunAsyncReturnsExitOnCancellation()
    {
        using var context = new SiteTestContext();
        var siteRunner = new SiteRunner(context.Configuration);
        SetCurrentSite(siteRunner, context.Site);
        var watcherService = new SiteWatcherService(context.Configuration);
        siteRunner.RegisterService(watcherService);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await SiteWatcherService.RunAsync(siteRunner, cts.Token);

        Assert.AreEqual(RunnerResult.Exit, result);
    }

    [Test]
    public void TestFileSystemEventBatchArgsCreatesEmptyList()
    {
        var args = new FileSystemEventBatchArgs();

        Assert.NotNull(args.FileEvents);
        Assert.AreEqual(0, args.FileEvents.Count);
    }

    [Test]
    public void TestSiteWatcherIgnoresDirectoryNotFoundDuringWatchAndEnumeration()
    {
        using var innerFs = new MemoryFileSystem();
        innerFs.CreateDirectory("/ephemeral");
        innerFs.CreateDirectory("/vanished");
        innerFs.CreateDirectory("/stable");

        using var racingFs = new RacingWatchFileSystem(
            innerFs,
            throwOnEnableForPath: path => path == "/ephemeral" ? new DirectoryNotFoundException("Gone before enable") : null,
            throwOnEnumerateForPath: path => path == "/vanished" ? new DirectoryNotFoundException("Gone before enumerate") : null);

        var fileSystems = new CustomRootFileSystems(racingFs);
        var config = new SiteConfiguration(new SiteLoggerFactory(defaultConsole: false), fileSystems);
        using var watcherService = new SiteWatcherService(config)
        {
            IsHandlingPath = _ => true,
        };

        Assert.DoesNotThrow(() => watcherService.Start());
    }

    [Test]
    public void TestSiteWatcherDoesNotHideNonDirectoryNotFoundErrors()
    {
        using var innerFs = new MemoryFileSystem();
        innerFs.CreateDirectory("/denied");

        using var failingFs = new RacingWatchFileSystem(
            innerFs,
            throwOnEnableForPath: path => path == "/denied" ? new UnauthorizedAccessException("Access denied") : null,
            throwOnEnumerateForPath: null);

        var fileSystems = new CustomRootFileSystems(failingFs);
        var config = new SiteConfiguration(new SiteLoggerFactory(defaultConsole: false), fileSystems);
        using var watcherService = new SiteWatcherService(config)
        {
            IsHandlingPath = _ => true,
        };

        Assert.Throws<UnauthorizedAccessException>(() => watcherService.Start());
    }

    private sealed class CustomRootFileSystems : SiteFileSystems
    {
        public CustomRootFileSystems(IFileSystem rootFileSystem)
        {
            InputFileSystem = rootFileSystem;
            OutputFileSystem = new MemoryFileSystem();
        }
    }

    private sealed class RacingWatchFileSystem : ComposeFileSystem
    {
        private readonly Func<UPath, Exception?>? _throwOnEnableForPath;
        private readonly Func<UPath, Exception?>? _throwOnEnumerateForPath;

        public RacingWatchFileSystem(
            IFileSystem fallback,
            Func<UPath, Exception?>? throwOnEnableForPath,
            Func<UPath, Exception?>? throwOnEnumerateForPath)
            : base(fallback, owned: false)
        {
            _throwOnEnableForPath = throwOnEnableForPath;
            _throwOnEnumerateForPath = throwOnEnumerateForPath;
        }

        protected override UPath ConvertPathToDelegate(UPath path) => path;

        protected override UPath ConvertPathFromDelegate(UPath path) => path;

        protected override IEnumerable<UPath> EnumeratePathsImpl(UPath path, string searchPattern, SearchOption searchOption, SearchTarget searchTarget)
        {
            var ex = _throwOnEnumerateForPath?.Invoke(path);
            if (ex is not null)
            {
                throw ex;
            }

            return base.EnumeratePathsImpl(path, searchPattern, searchOption, searchTarget);
        }

        protected override IFileSystemWatcher WatchImpl(UPath path)
        {
            return new ThrowingWatcher(this, path, _throwOnEnableForPath?.Invoke(path));
        }

        private sealed class ThrowingWatcher : Zio.FileSystems.FileSystemWatcher
        {
            private readonly Exception? _exceptionOnEnable;

            public ThrowingWatcher(IFileSystem fileSystem, UPath path, Exception? exceptionOnEnable)
                : base(fileSystem, path)
            {
                _exceptionOnEnable = exceptionOnEnable;
            }

            public override bool EnableRaisingEvents
            {
                get => base.EnableRaisingEvents;
                set
                {
                    if (value && _exceptionOnEnable is not null)
                    {
                        throw _exceptionOnEnable;
                    }

                    base.EnableRaisingEvents = value;
                }
            }
        }
    }

    private static void SetCurrentSite(SiteRunner runner, SiteObject site)
    {
        var property = typeof(SiteRunner).GetProperty("CurrentSite", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (property is null)
        {
            throw new InvalidOperationException("Unable to access SiteRunner.CurrentSite");
        }

        property.SetValue(runner, site);
    }

    private sealed class CapturingBuildCommandRunner : BuildCommandRunner
    {
        public RunnerResult ResultToReturn { get; set; }

        public string? CapturedEnvironment { get; private set; }

        public bool CapturedSingleThreaded { get; private set; }

        protected override Task<RunnerResult> RunAsyncImpl(SiteRunner runner, CancellationToken cancellationToken)
        {
            CapturedEnvironment = runner.CurrentSite?.Environment;
            CapturedSingleThreaded = runner.Config.SingleThreaded;
            return Task.FromResult(ResultToReturn);
        }
    }
}
