using RagEval.Judges;

namespace RagEval.Tests.Infrastructure;

/// <summary>A scriptable judge: answers by matching prompt fragments, and records concurrency and call counts.</summary>
internal sealed class FakeJudge : IUsageReportingJudge
{
    private readonly List<(string Fragment, Func<string, string> Respond)> _rules = [];
    private int _inFlight;
    private int _calls;

    public int Calls => _calls;

    public int MaxObservedConcurrency { get; private set; }

    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    public long? InputTokensPerCall { get; set; }

    public long? OutputTokensPerCall { get; set; }

    public List<string> Prompts { get; } = [];

    public FakeJudge On(string promptFragment, string response) => On(promptFragment, _ => response);

    public FakeJudge On(string promptFragment, Func<string, string> respond)
    {
        _rules.Add((promptFragment, respond));
        return this;
    }

    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default) =>
        (await CompleteWithUsageAsync(systemPrompt, userPrompt, ct)).Text;

    public async Task<JudgeCompletion> CompleteWithUsageAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _calls);
        int now = Interlocked.Increment(ref _inFlight);
        lock (_rules)
        {
            MaxObservedConcurrency = Math.Max(MaxObservedConcurrency, now);
            Prompts.Add(userPrompt);
        }

        try
        {
            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, ct);
            }
            else
            {
                await Task.Yield();
            }

            foreach ((string fragment, Func<string, string> respond) in _rules)
            {
                if (userPrompt.Contains(fragment, StringComparison.Ordinal))
                {
                    return new JudgeCompletion(respond(userPrompt), InputTokensPerCall, OutputTokensPerCall);
                }
            }

            throw new InvalidOperationException($"No fake response configured for prompt: {userPrompt[..Math.Min(80, userPrompt.Length)]}");
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    /// <summary>A judge that scores every default metric 1.0 for any input.</summary>
    public static FakeJudge AllPerfect() => new FakeJudge()
        .On("Extract all distinct factual claims made in the following answer", """{"claims":["c1"]}""")
        .On("Extract all distinct factual claims made in the following ground truth", """{"claims":["g1"]}""")
        .On("Determine whether the following claim is fully supported", """{"supported":true,"reason":"ok"}""")
        .On("generate exactly 3 questions", """{"questions":["q1","q2","q3"]}""")
        .On("Score how semantically similar", """{"similarity":1.0}""")
        .On("contributed useful information", """{"useful":true,"reason":"ok"}""")
        .On("from a ground truth answer is present in", """{"covered":true,"reason":"ok"}""");
}
