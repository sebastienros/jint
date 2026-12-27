#:property PublishAot=false
// Builds the documentation site, docs/. Run it from anywhere in the repository:
//
//   dotnet run tools/docs/docs.cs -- samples            copy the compiled samples into the pages
//   dotnet run tools/docs/docs.cs -- samples --check    fail when a page has an old copy
//   dotnet run tools/docs/docs.cs -- inputs             what the site takes from the code: API reference and playground
//   dotnet run tools/docs/docs.cs -- build              check and compile the samples, make the inputs, build and check the site
//
// `dotnet douze serve -s docs` shows the site while you write. It works without the inputs, then without their pages.
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

string root = Path.GetFullPath(Path.Combine(ThisFile(), "../../.."));
string docs = Path.Combine(root, "docs");

return args switch
{
    ["samples"] => Samples(check: false),
    ["samples", "--check"] => Samples(check: true),
    ["inputs"] => await Inputs(),
    ["build"] => Samples(check: true) is 0 && Compile() is 0 && await Inputs() is 0 ? Site() : 1,
    _ => Fail("Usage: dotnet run tools/docs/docs.cs -- samples [--check] | inputs | build"),
};

// A sample is a `#region docs:name` in docs/snippets, which compiles. A page names it between two comments:
// <!-- snippet: name --> and <!-- endSnippet -->.
int Samples(bool check)
{
    var samples = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (string file in Files(Path.Combine(docs, "snippets"), "*.cs"))
    {
        string text = Read(file);
        MatchCollection regions = Regex.Matches(text, @"^[ \t]*#region docs:(\S+)\n(.*?)\n[ \t]*#endregion", RegexOptions.Multiline | RegexOptions.Singleline);
        if (regions.Count != Regex.Count(text, "#region docs:"))
        {
            return Fail($"{Name(file)}: a region has no #endregion");
        }

        foreach (Match region in regions)
        {
            string[] lines = region.Groups[2].Value.Trim('\n').Split('\n');
            int indent = lines.Where(line => line.Trim() is not "").Select(line => line.Length - line.TrimStart().Length).DefaultIfEmpty().Min();
            string sample = string.Join('\n', lines.Select(line => line.Length > indent ? line[indent..] : "")).TrimEnd();
            if (sample is "" || sample.Contains("#region") || !samples.TryAdd(region.Groups[1].Value, sample))
            {
                return Fail($"{Name(file)}: sample {region.Groups[1].Value} is empty, contains another region, or exists twice");
            }
        }
    }

    var used = new HashSet<string>(StringComparer.Ordinal);
    var errors = new List<string>();
    int old = 0;
    IEnumerable<string> pages = [.. Files(Path.Combine(docs, "_content"), "*.md"), .. Files(root, "README.md", nested: false), .. Directory.GetDirectories(root, "Jint*").SelectMany(folder => Files(folder, "README.md", nested: false))];
    foreach (string page in pages)
    {
        string text = Read(page);
        var here = new HashSet<string>(StringComparer.Ordinal);
        string next = Regex.Replace(text, @"(?<=^<!-- snippet: (?<name>\S+) -->\n)((?<fence>```[^\n]*\n).*?\n```\n)?(?=<!-- endSnippet -->$)", match =>
        {
            string name = match.Groups["name"].Value;
            here.Add(name);
            used.Add(name);
            return samples.TryGetValue(name, out string? sample) ? $"{(match.Groups["fence"] is { Success: true, Value: var fence } ? fence : "```csharp\n")}{sample}\n```\n" : match.Value;
        }, RegexOptions.Multiline | RegexOptions.Singleline);

        errors.AddRange(Regex.Matches(text, @"^<!-- snippet: (\S+) -->$", RegexOptions.Multiline).Select(match => match.Groups[1].Value)
            .Where(name => !here.Contains(name) || !samples.ContainsKey(name)).Select(name => $"{Name(page)}: no sample {name}, or no endSnippet after it"));
        if (text != next)
        {
            old++;
            Console.WriteLine($"{(check ? "old copy" : "updated")}: {Name(page)}");
            if (!check)
            {
                File.WriteAllText(page, next);
            }
        }
    }

    errors.AddRange(samples.Keys.Except(used).Select(name => $"no page shows the sample {name}"));
    if (errors.Count > 0)
    {
        return Fail(string.Join('\n', errors));
    }

    Console.WriteLine($"{samples.Count} samples, {old} pages {(check ? "with an old copy" : "updated")}");
    return check && old > 0 ? Fail("Run `dotnet run tools/docs/docs.cs -- samples` and commit the pages.") : 0;
}

// The samples of 5 use the libraries of this commit, those of 4.x the released package.
int Compile() => Files(Path.Combine(docs, "snippets"), "*.csproj").Sum(project => Run("dotnet", "build", Name(project), "-c", "Release", "-v", "quiet", "-nologo"));

async Task<int> Inputs()
{
    // The API reference of 5 is that of this commit. Jint.Browser.Mcp references the five other libraries.
    string current = Folder("_api/5");
    if (Run("dotnet", "build", "Jint.Browser.Mcp/Jint.Browser.Mcp.csproj", "-c", "Release", "-f", "net10.0", "-v", "quiet", "-nologo") is not 0 and var build)
    {
        return build;
    }

    foreach (string library in new[] { "Jint", "Jint.Localization", "Jint.HtmlParser", "Jint.DevTools", "Jint.Browser", "Jint.Browser.Mcp" })
    {
        File.Copy(Path.Combine(root, "artifacts/bin/Jint.Browser.Mcp/release_net10.0", library + ".dll"), Path.Combine(current, library + ".dll"));
        File.Copy(Path.Combine(root, "artifacts/bin/Jint.Browser.Mcp/release_net10.0", library + ".xml"), Path.Combine(current, library + ".xml"));
    }

    // The API reference of 4.x is that of the released package which docs/_data/versions.yml names.
    string stable = Folder("_api/4.x");
    string version = Regex.Match(Read(Path.Combine(docs, "_data/versions.yml")), @"package: ""([\d.]+)""").Groups[1].Value;
    using (var http = new HttpClient())
    using (var package = new ZipArchive(new MemoryStream(await http.GetByteArrayAsync($"https://api.nuget.org/v3-flatcontainer/jint/{version}/jint.{version}.nupkg"))))
    {
        foreach (string name in new[] { "Jint.dll", "Jint.xml" })
        {
            package.GetEntry("lib/net10.0/" + name)!.ExtractToFile(Path.Combine(stable, name));
        }
    }

    // The playground runs Jint as WebAssembly. Only wwwroot of the output belongs on the site.
    string output = Path.Combine(root, "artifacts/playground");
    if (Directory.Exists(output))
    {
        Directory.Delete(output, recursive: true);
    }

    if (Run("dotnet", "publish", "Jint.Playground/Jint.Playground.csproj", "-c", "Release", "-v", "quiet", "-nologo", "-o", output) is not 0 and var publish)
    {
        return publish;
    }

    string runtime = Path.Combine(docs, "_content/playground-runtime");
    if (Directory.Exists(runtime))
    {
        Directory.Delete(runtime, recursive: true);
    }

    foreach (string file in Files(Path.Combine(output, "wwwroot"), "*"))
    {
        string target = Path.Combine(runtime, Path.GetRelativePath(Path.Combine(output, "wwwroot"), file));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(file, target);
    }

    Console.WriteLine($"API of {version} and of this commit, playground of {Files(runtime, "*").Sum(file => new FileInfo(file).Length) / 1_000_000} MB");
    return 0;

    string Folder(string name)
    {
        string folder = Path.Combine(docs, name);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        return Directory.CreateDirectory(folder).FullName;
    }
}

// `build` is the number after ?v= in the addresses of worker.js, whose runtime has to match it, and of open-link.js.
int Site() => Run("dotnet", "douze", "build", "-s", "docs", "--plain", "--var", "build=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());

int Run(string command, params string[] arguments)
{
    Console.WriteLine($"> {command} {string.Join(' ', arguments)}");
    using Process process = Process.Start(new ProcessStartInfo(command, arguments) { WorkingDirectory = root })!;
    process.WaitForExit();
    return process.ExitCode;
}

static IEnumerable<string> Files(string folder, string pattern, bool nested = true) => Directory
    .EnumerateFiles(folder, pattern, nested ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
    .Where(file => !Regex.IsMatch(Path.GetRelativePath(folder, file), @"(^|[\\/])(bin|obj)[\\/]")).Order(StringComparer.Ordinal);

string Name(string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

static string Read(string file) => File.ReadAllText(file).ReplaceLineEndings("\n");

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}

static string ThisFile([CallerFilePath] string path = "") => path;
