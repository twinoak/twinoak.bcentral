using System.Text.Json.Nodes;
using BCentral.Hub.Core.Journal;

namespace BCentral.Hub.Box;

// The hub's own answer to the last POST /box/apply (P5-35): the agent's result with the passwords
// item the hub decided. The agent writes the same result into its status as `lastApply` in the
// same step, but with its own `unchanged` for the passwords (it never sees one). A wizard whose
// answer was lost on the way — the box's wifi restarts under the tab during the apply — reads the
// apply off the status instead, so the status carries this answer while both name the same apply
// (the same `at`), and the agent's copy otherwise (an apply at boot, or before this hub started).
public sealed class LastApplyAnswer
{
    private readonly object gate = new();
    private JsonObject? answer;

    public void Keep(JsonObject result)
    {
        lock (gate)
        {
            answer = Fields.Clone(result);
        }
    }

    // The kept answer when it is the apply of that time, else null.
    public JsonObject? For(string? at)
    {
        lock (gate)
        {
            if (answer is null || at is null || Fields.String(answer, "at") != at)
            {
                return null;
            }
            return Fields.Clone(answer);
        }
    }
}
