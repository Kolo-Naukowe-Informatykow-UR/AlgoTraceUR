using Microsoft.Extensions.AI;

namespace ToolCallingSandbox.Tasks;

// hidden state the model can only read and change through tools
public abstract class TaskEnvironment(TaskInstance instance)
{
    private readonly Dictionary<string, int> _errorCounts = [];

    public TaskInstance Instance { get; } = instance;
    public abstract string FinalToolName { get; }
    public bool IsFinished { get; protected set; }
    public int StateChanges { get; protected set; }
    public IReadOnlyDictionary<string, int> ErrorCounts => _errorCounts;

    public abstract IList<AITool> CreateTools();

    // pure check of the hidden state, independent of IsFinished
    public abstract bool Verify();

    // short text of the final state for the run record
    public abstract string DescribeState();

    public static TaskEnvironment Create(TaskInstance instance) => instance.Family switch
    {
        TaskFamilies.Sort => new SortingEnvironment(instance),
        TaskFamilies.Search => new SearchEnvironment(instance),
        TaskFamilies.Hanoi => new HanoiEnvironment(instance),
        _ => throw new ArgumentException($"unknown family '{instance.Family}'", nameof(instance)),
    };

    // counts the category and changes no state
    protected string Error(string category, string message)
    {
        _errorCounts[category] = _errorCounts.GetValueOrDefault(category) + 1;
        return $"error: {category}: {message}";
    }

    // every call after the final tool is rejected, checked first
    protected string? CheckNotFinished() =>
        IsFinished ? Error("already_finished", "the task is already finished") : null;
}
