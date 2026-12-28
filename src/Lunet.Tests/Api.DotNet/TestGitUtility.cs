// Copyright (c) Alexandre Mutel. All rights reserved.
// This file is licensed under the BSD-Clause 2 license.
// See the license.txt file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.DocAsCode.Common;
using Microsoft.DocAsCode.Common.Git;
using NUnit.Framework;

namespace Lunet.Tests.Api.DotNet;

[NonParallelizable]
public class TestGitUtility
{
    [Test]
    public void TestTryGetFileDetailCachesFailurePerGitRootWithoutCommitAndLogsOnce()
    {
        var repoDir = CreateTempDirectory();
        var listener = new CapturingLoggerListener();
        Logger.RegisterListener(listener);
        try
        {
            RunGit(repoDir, "init");

            var firstFile = Path.Combine(repoDir, "src", "First.cs");
            var secondFile = Path.Combine(repoDir, "src", "Nested", "Second.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(firstFile)!);
            Directory.CreateDirectory(Path.GetDirectoryName(secondFile)!);
            File.WriteAllText(firstFile, "class First {}");
            File.WriteAllText(secondFile, "class Second {}");

            // First call fails because the repo has no commit and no origin remote.
            var firstResult = GitUtility.TryGetFileDetail(firstFile);
            Assert.IsNull(firstResult);
            var warningCountAfterFirst = listener.Warnings.Count;
            Assert.AreEqual(1, warningCountAfterFirst, "Expected one warning for the failing git repository.");

            // Now make the repository valid by adding a commit and an origin remote.
            RunGit(repoDir, "config user.email test@example.com");
            RunGit(repoDir, "config user.name Test");
            RunGit(repoDir, "add .");
            RunGit(repoDir, "commit -m init");
            RunGit(repoDir, "remote add origin https://github.com/example/repo.git");

            // A subsequent call for another file in the same repo must return the cached failure
            // without spawning git again or logging another warning.
            var secondResult = GitUtility.TryGetFileDetail(secondFile);
            Assert.IsNull(secondResult, "Expected cached null result from the earlier failure for this git root.");
            Assert.AreEqual(warningCountAfterFirst, listener.Warnings.Count, "Warning should only be logged once per repository.");
        }
        finally
        {
            Logger.UnregisterListener(listener);
            DeleteDirectorySafe(repoDir);
        }
    }

    [Test]
    public void TestTryGetFileDetailCachesFailurePerGitRootWithoutOriginRemoteAndLogsOnce()
    {
        var repoDir = CreateTempDirectory();
        var listener = new CapturingLoggerListener();
        Logger.RegisterListener(listener);
        try
        {
            RunGit(repoDir, "init");
            RunGit(repoDir, "config user.email test@example.com");
            RunGit(repoDir, "config user.name Test");

            var firstFile = Path.Combine(repoDir, "A.cs");
            var secondFile = Path.Combine(repoDir, "Sub", "B.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(secondFile)!);
            File.WriteAllText(firstFile, "class A {}");
            File.WriteAllText(secondFile, "class B {}");
            RunGit(repoDir, "add .");
            RunGit(repoDir, "commit -m init");
            RunGit(repoDir, "remote add upstream https://github.com/example/upstream.git");

            // Fails because remote.origin.url is missing.
            var firstResult = GitUtility.TryGetFileDetail(firstFile);
            Assert.IsNull(firstResult);
            Assert.AreEqual(1, listener.Warnings.Count, "Expected one warning when origin remote is missing.");

            // Add origin after the failure has been observed.
            RunGit(repoDir, "remote add origin https://github.com/example/repo.git");

            var secondResult = GitUtility.TryGetFileDetail(secondFile);
            Assert.IsNull(secondResult, "Expected cached null result after missing-origin failure.");
            Assert.AreEqual(1, listener.Warnings.Count, "Warning should only be logged once per repository.");
        }
        finally
        {
            Logger.UnregisterListener(listener);
            DeleteDirectorySafe(repoDir);
        }
    }

    [Test]
    public void TestTryGetFileDetailSucceedsForValidRepository()
    {
        var repoDir = CreateTempDirectory();
        try
        {
            RunGit(repoDir, "init");
            RunGit(repoDir, "config user.email test@example.com");
            RunGit(repoDir, "config user.name Test");

            var file = Path.Combine(repoDir, "src", "Valid.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "class Valid {}");
            RunGit(repoDir, "add .");
            RunGit(repoDir, "commit -m init");
            RunGit(repoDir, "remote add origin https://github.com/example/valid-repo.git");

            var detail = GitUtility.TryGetFileDetail(file);
            Assert.NotNull(detail);
            Assert.AreEqual("https://github.com/example/valid-repo.git", detail.RemoteRepositoryUrl);
            StringAssert.EndsWith("src/Valid.cs", detail.RelativePath);
        }
        finally
        {
            DeleteDirectorySafe(repoDir);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lunet-git-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void RunGit(string workingDirectory, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "git",
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("Unable to start git process.");

        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode, $"git {arguments} failed: {stderr}\n{stdout}");
    }

    private static void DeleteDirectorySafe(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch
        {
        }
    }

    private sealed class CapturingLoggerListener : ILoggerListener
    {
        public List<string> Warnings { get; } = new();

        public void WriteLine(ILogItem item)
        {
            if (item.LogLevel == LogLevel.Warning)
            {
                Warnings.Add(item.Message);
            }
        }

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }
}
