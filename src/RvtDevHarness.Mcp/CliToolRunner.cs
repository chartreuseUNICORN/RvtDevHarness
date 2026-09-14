using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using ModelContextProtocol.Protocol;
using RvtDevHarness.Cli;

namespace RvtDevHarness.Mcp
{
    /// <summary>What one in-process CLI verb invocation produced.</summary>
    public sealed class ToolOutcome
    {
        public int ExitCode { get; }
        public string Stdout { get; }
        public string Stderr { get; }

        public ToolOutcome(int exitCode, string stdout, string stderr)
        {
            ExitCode = exitCode;
            Stdout = stdout ?? string.Empty;
            Stderr = stderr ?? string.Empty;
        }
    }

    /// <summary>
    /// Runs <see cref="ICommand"/> implementations in-process against a freshly built
    /// <see cref="CliEnvironment"/>, capturing stdout/stderr instead of writing to the console.
    /// Invocations are serialised: the shim serves one request at a time, and <c>last-run.json</c> plus the
    /// snippet scratch directory are shared mutable state.
    /// </summary>
    public sealed class CliToolRunner
    {
        private readonly Func<string?, CliEnvironment> _environmentFactory;
        private readonly string? _defaultRepo;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

        /// <param name="environmentFactory">Builds a CliEnvironment for a resolved repo directory.</param>
        /// <param name="defaultRepo">Repo used when a tool call does not name one.</param>
        public CliToolRunner(Func<string?, CliEnvironment> environmentFactory, string? defaultRepo)
        {
            _environmentFactory = environmentFactory ?? throw new ArgumentNullException(nameof(environmentFactory));
            _defaultRepo = defaultRepo;
        }

        /// <param name="args">
        /// The full CLI argument vector INCLUDING the leading verb, exactly as a user would type it. The
        /// verb is stripped before the command runs, because <see cref="RvtDevHarness.Cli.Program"/>
        /// hands each <see cref="ICommand"/> only the arguments that follow its own name.
        /// </param>
        public ToolOutcome Run(ICommand command, string[] args, string? repo)
        {
            if (args.Length > 0 && string.Equals(args[0], command.Name, StringComparison.Ordinal))
            {
                var rest = new string[args.Length - 1];
                Array.Copy(args, 1, rest, 0, rest.Length);
                args = rest;
            }

            var resolvedRepo = string.IsNullOrWhiteSpace(repo) ? _defaultRepo : repo;

            _gate.Wait();
            try
            {
                var env = _environmentFactory(resolvedRepo);
                int exitCode;
                try
                {
                    exitCode = command.Run(args, env);
                }
                catch (Exception ex)
                {
                    return new ToolOutcome(1, Text(env.Out), Append(Text(env.Error), $"Unhandled error: {ex.Message}"));
                }

                return new ToolOutcome(exitCode, Text(env.Out), Text(env.Error));
            }
            catch (Exception ex)
            {
                return new ToolOutcome(1, string.Empty, $"Unhandled error: {ex.Message}");
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Shapes an outcome as an MCP tool result: human-readable text (stdout, then stderr behind a
        /// separator) plus structured content carrying the exit code the CLI would have returned.
        /// </summary>
        public static CallToolResult ToCallToolResult(ToolOutcome outcome)
        {
            return ToCallToolResult(outcome, null, null);
        }

        /// <summary>
        /// The same shaping with two seams the preview tools need: <paramref name="textOverride"/> replaces
        /// stdout as the human-readable body (stderr is still appended behind the separator), and
        /// <paramref name="extraStructured"/> adds fields alongside exitCode/stdout/stderr. Extra fields
        /// never overwrite those three - an agent must be able to read exitCode unconditionally.
        /// </summary>
        public static CallToolResult ToCallToolResult(
            ToolOutcome outcome,
            string? textOverride,
            IEnumerable<KeyValuePair<string, object?>>? extraStructured)
        {
            var text = new StringBuilder(textOverride ?? outcome.Stdout);
            if (outcome.Stderr.Length > 0)
            {
                if (text.Length > 0 && text[text.Length - 1] != '\n')
                {
                    text.Append(Environment.NewLine);
                }
                text.Append("--- stderr ---").Append(Environment.NewLine).Append(outcome.Stderr);
            }

            var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (extraStructured != null)
            {
                foreach (var pair in extraStructured)
                {
                    fields[pair.Key] = pair.Value;
                }
            }

            fields["exitCode"] = outcome.ExitCode;
            fields["stdout"] = outcome.Stdout;
            fields["stderr"] = outcome.Stderr;

            var structured = JsonSerializer.SerializeToElement(fields);

            return new CallToolResult
            {
                Content = new List<ContentBlock> { new TextContentBlock { Text = text.ToString() } },
                StructuredContent = structured,
                IsError = outcome.ExitCode != 0,
            };
        }

        /// <summary>
        /// The production environment factory: the same seams <see cref="CliEnvironment.CreateDefault"/>
        /// wires, but with in-memory writers and the requested repo as the working directory.
        /// </summary>
        public static CliEnvironment CreateProductionEnvironment(string? repo)
        {
            return new CliEnvironment(
                new ProcessLister(),
                new PipeProber(),
                new FileHasher(),
                new ShimLocator(),
                new StringWriter(),
                new StringWriter(),
                repo ?? Environment.CurrentDirectory);
        }

        private static string Text(TextWriter writer)
        {
            return writer is StringWriter sw ? sw.ToString() : string.Empty;
        }

        private static string Append(string existing, string line)
        {
            if (existing.Length == 0)
            {
                return line;
            }
            return existing.EndsWith("\n", StringComparison.Ordinal) ? existing + line : existing + Environment.NewLine + line;
        }
    }
}
