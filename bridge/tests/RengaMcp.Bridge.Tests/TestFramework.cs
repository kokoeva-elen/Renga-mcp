using System.Diagnostics;
using System.Reflection;

namespace RengaMcp.Bridge.Tests;

/// <summary>Marks a test method (public, parameterless, void or Task).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class FactAttribute : Attribute
{
}

public sealed class AssertionException : Exception
{
    public AssertionException(string message)
        : base(message)
    {
    }
}

/// <summary>Minimal assertion helpers.</summary>
public static class Assert
{
    public static void True(bool condition, string? message = null)
    {
        if (!condition)
        {
            throw new AssertionException(message ?? "Expected true.");
        }
    }

    public static void False(bool condition, string? message = null) => True(!condition, message ?? "Expected false.");

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new AssertionException((message is null ? string.Empty : message + ": ") + $"expected <{expected}>, got <{actual}>.");
        }
    }

    public static void Near(double expected, double actual, double tolerance = 1e-9)
    {
        if (Math.Abs(expected - actual) > tolerance)
        {
            throw new AssertionException($"expected {expected} ± {tolerance}, got {actual}.");
        }
    }

    public static T NotNull<T>(T? value, string? message = null)
        where T : class
    {
        return value ?? throw new AssertionException(message ?? "Expected a non-null value.");
    }

    public static void Null(object? value, string? message = null)
    {
        if (value is not null)
        {
            throw new AssertionException(message ?? $"Expected null, got <{value}>.");
        }
    }

    public static void Contains(string expectedSubstring, string actual)
    {
        if (!actual.Contains(expectedSubstring, StringComparison.Ordinal))
        {
            throw new AssertionException($"Expected <{actual}> to contain <{expectedSubstring}>.");
        }
    }

    public static TException Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new AssertionException($"Expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
        }

        throw new AssertionException($"Expected {typeof(TException).Name}, but nothing was thrown.");
    }

    public static Errors.BridgeException ThrowsCode(string code, Action action)
    {
        var ex = Throws<Errors.BridgeException>(action);
        Equal(code, ex.Code, "error code (" + ex.Message + ")");
        return ex;
    }
}

/// <summary>Discovers and runs [Fact] methods. Exit code 0 when all pass.</summary>
public static class TestRunner
{
    public static async Task<int> Main(string[] args)
    {
        if (args.FirstOrDefault() == "--serve-fake")
        {
            // TEST-ONLY: serves the in-memory fake project over the real bridge protocol so that the
            // TypeScript end-to-end tests can exercise MCP client → server → bridge without Renga.
            // This mode exists only in the test assembly, never in RengaMcp.Bridge itself.
            Logging.Log.SetWriter(Console.Error);
            var fixture = DemoFixtures.Standard();
            return await BridgeHost.ServeAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), new BridgeOptions(), fixture.Model.Provider()).ConfigureAwait(false);
        }

        var filter = args.FirstOrDefault();
        var tests = typeof(TestRunner).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                .Where(m => m.GetCustomAttribute<FactAttribute>() is not null)
                .Select(m => (Type: t, Method: m)))
            .Where(x => filter is null || (x.Type.Name + "." + x.Method.Name).Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Type.Name, StringComparer.Ordinal).ThenBy(x => x.Method.Name, StringComparer.Ordinal)
            .ToList();

        Logging.Log.SetWriter(TextWriter.Null);
        var failed = new List<string>();
        var sw = Stopwatch.StartNew();
        foreach (var (type, method) in tests)
        {
            var name = type.Name + "." + method.Name;
            try
            {
                var instance = method.IsStatic ? null : Activator.CreateInstance(type);
                var result = method.Invoke(instance, null);
                if (result is Task task)
                {
                    var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(30))).ConfigureAwait(false);
                    if (finished != task)
                    {
                        throw new AssertionException("Test timed out after 30 s.");
                    }

                    await task.ConfigureAwait(false);
                }

                Console.WriteLine("  PASS " + name);
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException { InnerException: { } i } ? i : ex;
                failed.Add(name);
                Console.WriteLine($"  FAIL {name}: {inner.GetType().Name}: {inner.Message}");
                Console.WriteLine("       " + (inner.StackTrace?.Split('\n').FirstOrDefault()?.Trim() ?? string.Empty));
            }
        }

        Console.WriteLine();
        Console.WriteLine($"{tests.Count - failed.Count} passed, {failed.Count} failed, {tests.Count} total ({sw.ElapsedMilliseconds} ms).");
        return failed.Count == 0 ? 0 : 1;
    }
}
