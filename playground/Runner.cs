using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace ZecPlayground;

internal enum Check { Build, Test, Proof }

internal record Input(bool Lean, string Source, string Symbol, string Cases)
{
    internal static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static Input Example(bool lean) => lean
        ? new(true, Resource("Review.lean").Replace("#print axioms conserved\n\n", ""), "conserved", "")
        : new(false, Resource("change.rt"), "reviewed",
            "3000000 2000000 2000 2000 = 998000\n3000000 2000000 1999 2000 = 0\n2002001 2000000 2000 2000 = 1");

    private string Identifier()
    {
        if (!Regex.IsMatch(Symbol, @"\A[A-Za-z_][A-Za-z0-9_]{0,63}\z", RegexOptions.CultureInvariant))
            throw new InvalidDataException("Name a single declaration with an ASCII identifier.");
        return Symbol;
    }

    // Each row is a concrete u64 example checked as an extra source contract.
    private string Examples()
    {
        var target = Identifier();
        int i = 0;
        var tests = new StringBuilder();
        foreach (var row in Cases.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string[] values = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (++i > 16 || values.Length is < 3 or > 10 || values[^2] != "=" ||
                !values[..^2].Append(values[^1]).All(x => ulong.TryParse(x, NumberStyles.None,
                    CultureInfo.InvariantCulture, out _)))
                throw new InvalidDataException("Use up to 16 rows like 20 10 1 = 9. Enter one to eight u64 arguments.");
            tests.Append($"\nfn playground_case_{i}(seed: u64) -> u64\n" +
                $"    ensures expected_{i} {{ result == {values[^1]} }}\n" +
                $"{{ {target}({string.Join(", ", values[..^2])}) }}\n");
        }
        if (i == 0) throw new InvalidDataException("Add a test row first.");
        return tests.ToString();
    }

    internal (string, string) Prepare(Check check, string scratch)
    {
        if (string.IsNullOrWhiteSpace(Source) || Encoding.UTF8.GetByteCount(Source) > 65536 ||
            Source.Contains('\0') || Cases.Length > 4096)
            throw new InvalidDataException("Enter a nonempty source up to 64 KiB. Cases have a 4096 character limit.");
        if (Lean)
        {
            const string flags = "-j1 -DwarningAsError=true ";
            string inspect = check == Check.Proof ? "\n#print axioms " + Identifier() + "\n" : "";
            return (Source + inspect, flags + (check == Check.Test ? "--run " : "") + "Model.lean");
        }
        if (check == Check.Proof) return (Source, "prove model.rt");
        return (Source + (check == Check.Test ? Examples() : ""),
            $"build model.rt --require-proofs --deny-assumptions -o \"{scratch}\\model.so\"");
    }
}

internal static class Runner
{
    internal static Isolation.Result Execute(CompilerSet tools, Input input, Check check, CancellationToken stop)
    {
        if (!tools.Verified) throw new InvalidOperationException("Check the toolchain first.");
        using var token = CancellationTokenSource.CreateLinkedTokenSource(stop, tools.Changed);
        token.Token.ThrowIfCancellationRequested();
        using var isolation = new Isolation();
        var scratch = isolation.Scratch();
        var (source, command) = input.Prepare(check, scratch);
        var folder = Directory.CreateTempSubdirectory("ZecProof-");
        try
        {
            isolation.ReadOnlyDirectory(folder);
            var path = folder.FullName;
            File.WriteAllText(Path.Combine(path, input.Lean ? "Model.lean" : "model.rt"), source);
            if (input.Lean)
            {
                Directory.CreateDirectory(Path.Combine(path, "fixtures"));
                File.WriteAllText(Path.Combine(path, "fixtures", "payments.txt"), Input.Resource("payments.txt"));
            }
            var result = isolation.Run(tools.Compiler(input.Lean), command, path, scratch, token.Token);
            token.Token.ThrowIfCancellationRequested();
            return result;
        }
        finally { folder.Delete(true); }
    }
}
