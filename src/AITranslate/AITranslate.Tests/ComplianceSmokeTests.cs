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
