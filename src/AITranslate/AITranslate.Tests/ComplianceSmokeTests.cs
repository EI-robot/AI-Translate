using System.Reflection;
using System.Runtime.Versioning;

namespace AITranslate.Tests;

public class ComplianceSmokeTests
{
    private static readonly string[] ForbiddenWindowsAssemblies =
    [
        "WindowsBase",
        "PresentationCore",
        "PresentationFramework",
        "System.Windows",
        "System.Windows.Forms"
    ];

    [Fact]
    public void License_PreservesOriginalMitNoticeAndAddsAiTranslateCopyright()
    {
        var root = FindRepoRoot();
        var license = File.ReadAllText(Path.Combine(root, "LICENSE"));

        Assert.Contains("The MIT License (MIT)", license);
        Assert.Contains("Copyright © 2022 zggsong zggsong@foxmail.com", license);
        Assert.Contains("AI-Translate", license);
        Assert.Contains("Permission is hereby granted, free of charge", license);

        var acknowledgmentsPath = Path.Combine(root, "ACKNOWLEDGMENTS.md");
        Assert.True(File.Exists(acknowledgmentsPath));

        var acknowledgments = File.ReadAllText(acknowledgmentsPath);
        Assert.Contains("zggsong", acknowledgments);
        Assert.Contains("STranslate", acknowledgments);
        Assert.Contains("https://github.com/STranslate/STranslate", acknowledgments);

        var gitignore = File.ReadAllText(Path.Combine(root, ".gitignore"));
        Assert.Contains(".superpowers/", gitignore);
        Assert.Contains(".artifacts/", gitignore);
        Assert.Contains("dist/", gitignore);
    }

    [Fact]
    public void Repository_HasNoLegacySTranslateArtifactsAndIncludesPackagingPipeline()
    {
        var root = FindRepoRoot();

        string[] forbiddenLegacyFiles =
        [
            "Sponsor.md",
            Path.Combine("src", "STranslate.slnx"),
            Path.Combine("images", "wechatpay.jpg"),
            Path.Combine("images", "alipay.jpg"),
            Path.Combine("images", "telegram_group.jpg"),
            "build.ps1",
            "post_build.ps1",
            Path.Combine(".github", "workflows", "dotnet.yml")
        ];

        foreach (var relativePath in forbiddenLegacyFiles)
        {
            Assert.False(
                File.Exists(Path.Combine(root, relativePath)),
                $"Legacy STranslate file should have been removed: {relativePath}");
        }

        string[] forbiddenLegacyDirs =
        [
            Path.Combine("src", "STranslate"),
            Path.Combine("src", "STranslate.Host"),
            Path.Combine("src", "STranslate.Plugin"),
            Path.Combine("src", "Plugins"),
            Path.Combine("src", "Tests"),
            Path.Combine("src", ".agents")
        ];

        foreach (var relativePath in forbiddenLegacyDirs)
        {
            Assert.False(
                Directory.Exists(Path.Combine(root, relativePath)),
                $"Legacy STranslate directory should have been removed: {relativePath}");
        }

        string[] requiredFiles =
        [
            "LICENSE",
            "ACKNOWLEDGMENTS.md",
            "README.md",
            "README_ZH.md",
            Path.Combine("scripts", "packaging", "package-windows.ps1"),
            Path.Combine("scripts", "packaging", "package-macos.sh"),
            Path.Combine("scripts", "packaging", "package-linux.sh"),
            Path.Combine(".github", "workflows", "ci-and-release.yml")
        ];

        foreach (var relativePath in requiredFiles)
        {
            Assert.True(
                File.Exists(Path.Combine(root, relativePath)),
                $"Required AI-Translate repository file is missing: {relativePath}");
        }

        var license = File.ReadAllText(Path.Combine(root, "LICENSE"));
        Assert.Contains("zggsong", license);
        Assert.Contains("AI-Translate", license);
    }

    [Fact]
    public void CommunityAndReleaseDocs_ContainNoResidualUpstreamUrlsOrContacts()
    {
        var root = FindRepoRoot();

        string[] forbiddenTokens =
        [
            "stranslate.zggsong.com",
            "zggsong@foxmail.com",
            "ZGGSONG/STranslate"
        ];

        var filesToScan = new List<string>
        {
            Path.Combine(root, "PRIVACY.md"),
            Path.Combine(root, "CHANGELOG.md")
        };

        var githubDir = Path.Combine(root, ".github");
        Assert.True(Directory.Exists(githubDir), ".github directory must exist.");
        filesToScan.AddRange(Directory.EnumerateFiles(githubDir, "*", SearchOption.AllDirectories));

        foreach (var filePath in filesToScan)
        {
            Assert.True(File.Exists(filePath), $"Expected file not found: {filePath}");
            var content = File.ReadAllText(filePath);
            var relativePath = Path.GetRelativePath(root, filePath);

            foreach (var token in forbiddenTokens)
            {
                Assert.DoesNotContain(
                    token,
                    content,
                    StringComparison.OrdinalIgnoreCase);
            }

            Assert.False(string.IsNullOrWhiteSpace(content), $"Scanned file must not be empty: {relativePath}");
        }

        // Confirm LICENSE and ACKNOWLEDGMENTS.md still preserve original MIT copyright and tribute.
        var license = File.ReadAllText(Path.Combine(root, "LICENSE"));
        Assert.Contains("Copyright © 2022 zggsong zggsong@foxmail.com", license);

        var acknowledgments = File.ReadAllText(Path.Combine(root, "ACKNOWLEDGMENTS.md"));
        Assert.Contains("zggsong", acknowledgments);
        Assert.Contains("https://github.com/STranslate/STranslate", acknowledgments);
    }

    [Theory]
    [InlineData("AITranslate.Core.dll")]
    [InlineData("AITranslate.LLM.dll")]
    public void CoreAndLlmAssemblies_HaveZeroWindowsOrWpfDependencies(string assemblyFileName)
    {
        var assemblyPath = Path.Combine(AppContext.BaseDirectory, assemblyFileName);
        Assert.True(File.Exists(assemblyPath), $"Expected assembly not found: {assemblyPath}");

        var assembly = Assembly.LoadFrom(assemblyPath);
        var referencedNames = assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToArray();

        foreach (var forbidden in ForbiddenWindowsAssemblies)
        {
            Assert.DoesNotContain(
                referencedNames,
                name => string.Equals(name, forbidden, StringComparison.OrdinalIgnoreCase));
        }

        var targetFramework = assembly.GetCustomAttribute<TargetFrameworkAttribute>();
        Assert.NotNull(targetFramework);
        Assert.StartsWith(".NETCoreApp,Version=v10.0", targetFramework!.FrameworkName, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LICENSE")) &&
                Directory.Exists(Path.Combine(dir.FullName, "src", "AITranslate")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing LICENSE and src/AITranslate.");
    }
}
