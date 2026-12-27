# Agents pane: tracking CPU, GPU and RAM per AI coding agent

Code: `src/SystemLoad/Sensors/AgentTracker.cs` (rules), `AgentEvidence.cs` (what is read), `src/SystemLoad/Ui/AgentsModel.cs` (rows).
The pane only observes. It never stops, signals or messages an agent.

## Rules, in order

1. **Agents** are recognised by executable name, plus part of the path where products share a name (`Kinds` in `AgentTracker.cs`). Each Claude Code session is its own agent, matched to `~/.claude/sessions/<pid>.json` by PID and exact creation time. LM Studio is a model server, so it is not listed.
2. **A process belongs to the nearest agent above it** in the process tree, so it is counted once. An agent started by a different agent gets its own row; its load is not added to the outer one. Helpers of the same product stay with their parent.
3. **A parent must be older than its child.** Otherwise the PID was reused and the link is ignored.
4. **Ancestry seen while the app runs is kept** after a parent exits, for as long as a descendant runs.
5. **An orphan** (its parent exited before the app saw it) is placed only on evidence it carries:
   - `CLAUDE_CODE_SESSION_ID` in its environment names the session. `CODEX_THREAD_ID`, `CODEX_SHELL` and `COPILOT_AGENT_SESSION_ID` name only the product, so they count only while exactly one agent of that product runs.
   - Otherwise its console host. MSYS tools (`bash`, `sleep`, `tail`) start each other with a stripped environment, but stay on the console that the agent's shell opened. This is ignored if a different agent uses the same console.
6. **Unattributed** holds console programs with a lost parent and no evidence, or with markers from two agents. They are not in the totals. Desktop apps with a lost parent (Discord, Plex) are ordinary and not listed.
7. The Claude desktop app sometimes starts work for a session. Its direct children are checked for the session marker first.

## Status

| Shown | Meaning |
|---|---|
| Working | Claude Code reports `busy` in its session file |
| Jobs running | Claude Code reports idle, but processes it started average over 0.5% of the CPU |
| Active | An app that reports no status is averaging over 0.5% of the CPU |
| Ended | The agent has exited and left processes running. The title comes from the desktop app's record of the session |

The time is the age of the agent's process. A resumed session starts again from zero.

## Limits

- Work in WSL2 and Docker runs inside `vmmemWSL` and cannot be split by agent. The pane shows its size when it reaches 5% CPU or an eighth of RAM, and always in the summary's tooltip.
- Elevated processes and those of other users cannot be read, so their orphans are not listed.
- GPU load adds up each process's busiest engine, capped at 100%, like "Group by name". It can exceed the card's own figure; see [sensors.md](sensors.md).
- A program an agent started and left open counts as that agent's, even if you now use it yourself.
- If a parent starts a child and exits between two samples, rule 5 decides.
- Session files and the console host value are undocumented and can change with an update. The pane then falls back to one row for Claude desktop.

## Privacy

Environment blocks hold secrets. `MarkerReader` keeps only the variables named above and clears its buffer after each read. Only title, folder, status and IDs are taken from session files. No command line or conversation text is shown or stored.

## Checked on 2026-12-27

- 29 live sessions compared with independently walked process trees: no member missing, no process in two groups. Detached jobs mattered: one idle session's tree used 0.05% CPU and its orphans 4.6%.
- Test orphans were placed correctly: with markers, through the console, and after a parent exited mid-run. Ones without evidence went to Unattributed.
- Cost: 13.8% of one thread against 11.4% for `main`, measured side by side for 32 s with 1,290 processes and nothing drawn (remote session disconnected).
