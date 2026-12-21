using System.Diagnostics;
using System.Text.RegularExpressions;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories;

/// <summary>
/// Npgsql ActivitySource의 명령을 기록한다. EF Core와 Dapper가 같은 NpgsqlCommand 경로를 쓰므로
/// 포트 호출이 보낸 SQL 문장 수를 저장소 구현과 무관하게 센다.
/// </summary>
internal sealed class NpgsqlCommandRecorder : IDisposable
{
    private const string QueryTextTag = "db.query.text";
    private static readonly Regex UpdateTarget =
        new(@"\bUPDATE\s+(?:""([^""]+)""|([A-Za-z_][\w.]*))", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly ActivityListener listener = new();
    private readonly List<Activity> activities = [];
    private readonly Lock gate = new();

    public NpgsqlCommandRecorder()
    {
        listener.ShouldListenTo = source => source.Name == "Npgsql";
        listener.Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded;
        listener.ActivityStarted = activity =>
        {
            lock (gate)
            {
                activities.Add(activity);
            }
        };
        ActivitySource.AddActivityListener(listener);
    }

    /// <summary>기록을 비운다. 포트 호출 직전에 호출해 호출의 명령만 남긴다.</summary>
    public void Clear()
    {
        lock (gate)
        {
            activities.Clear();
        }
    }

    /// <summary>기록된 Npgsql 명령 수다. 한 명령이 여러 SQL 문장을 담을 수 있으므로 <see cref="Statements"/>와 구분한다.</summary>
    public int CommandCount
    {
        get
        {
            lock (gate)
            {
                return activities.Count(activity =>
                    activity.TagObjects.Any(tag => tag.Key == QueryTextTag && tag.Value is string));
            }
        }
    }

    /// <summary>기록된 명령을 top-level 문장 단위로 나눈 것이다. EF Core 배치는 한 명령에 여러 문장을 담는다.</summary>
    public IReadOnlyList<string> Statements
    {
        get
        {
            lock (gate)
            {
                return activities
                    .Select(activity => activity.TagObjects.FirstOrDefault(tag => tag.Key == QueryTextTag).Value as string)
                    .Where(statement => statement is not null)
                    .Select(statement => statement!)
                    .SelectMany(SplitStatements)
                    .ToArray();
            }
        }
    }

    /// <summary>SELECT·WITH으로 시작하는 조회 문장이다.</summary>
    public IReadOnlyList<string> Queries => Statements.Where(IsQuery).ToArray();

    /// <summary>기록된 UPDATE 문장의 대상 테이블이다.</summary>
    public IReadOnlyList<string> UpdateTargets => Statements.SelectMany(FindUpdateTargets).ToArray();

    public void Dispose() => listener.Dispose();

    private static bool IsQuery(string statement) =>
        statement.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
        || statement.StartsWith("WITH", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> FindUpdateTargets(string statement)
    {
        foreach (Match match in UpdateTarget.Matches(statement))
        {
            yield return (match.Groups[1].Value.Length > 0 ? match.Groups[1].Value : match.Groups[2].Value).ToUpperInvariant();
        }
    }

    private static IEnumerable<string> SplitStatements(string commandText)
    {
        var start = 0;
        var index = 0;
        while (index < commandText.Length)
        {
            var character = commandText[index];
            switch (character)
            {
                case '\'':
                case '"':
                    index = SkipQuoted(commandText, index, character);
                    break;
                case '-' when index + 1 < commandText.Length && commandText[index + 1] == '-':
                    index = commandText.IndexOf('\n', index);
                    if (index < 0)
                    {
                        index = commandText.Length;
                    }

                    break;
                case '/':
                    var commentEnd = commandText.IndexOf("*/", index + 2, StringComparison.Ordinal);
                    index = commentEnd < 0 ? commandText.Length : commentEnd + 2;
                    break;
                case '$':
                    index = SkipDollarQuoted(commandText, index);
                    break;
                case ';':
                    var statement = commandText[start..index].Trim();
                    if (statement.Length > 0)
                    {
                        yield return statement;
                    }

                    start = ++index;
                    break;
                default:
                    index++;
                    break;
            }
        }

        var last = commandText[start..].Trim();
        if (last.Length > 0)
        {
            yield return last;
        }
    }

    private static int SkipQuoted(string text, int opening, char quote)
    {
        var index = opening + 1;
        while (index < text.Length)
        {
            if (text[index] == quote)
            {
                if (index + 1 < text.Length && text[index + 1] == quote)
                {
                    index += 2;
                    continue;
                }

                return index + 1;
            }

            index++;
        }

        return index;
    }

    private static int SkipDollarQuoted(string text, int opening)
    {
        var tagEnd = opening;
        while (tagEnd < text.Length && (char.IsLetterOrDigit(text[tagEnd]) || text[tagEnd] == '_'))
        {
            tagEnd++;
        }

        if (tagEnd >= text.Length || text[tagEnd] != '$')
        {
            return opening + 1;
        }

        var tag = text[opening..(tagEnd + 1)];
        var closing = text.IndexOf(tag, tagEnd + 1, StringComparison.Ordinal);
        return closing < 0 ? text.Length : closing + tag.Length;
    }
}
