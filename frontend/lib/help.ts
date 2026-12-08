// What each page is for, shown in the "?" page guide. Keyed by route pattern; [x] matches one path segment.

export type Guide = {
  title: string;
  /** Breadcrumb section the page sits in. */
  section: string;
  /** One-paragraph answer to "what is this page?" */
  lead: string;
  /** What you should expect to see on the page. */
  see?: string[];
  /** Steps to get something done. */
  steps?: string[];
  /** Terms used on the page. */
  terms?: [string, string][];
  tip?: string;
};

const GUIDES: Record<string, Guide> = {
  "/login": {
    title: "Sign in", section: "Account",
    lead: "Sign in with the username and password an administrator created for you.",
  },
  "/": {
    title: "Dashboard", section: "Operations",
    lead: "A summary of the system: how much test data is stored, how the most recent run performed, and what is waiting for a person.",
    see: [
      "<b>Stat tiles</b>: datasets and records stored, completed runs, and the two headline results of the latest run.",
      "<b>Running now</b>: progress of any dataset generation, upload or run still in progress.",
      "<b>Latest run metrics</b>: every evaluation metric for the newest run, each with a one-line meaning.",
      "<b>Exception queue</b>: open and resolved cases by type and priority (only when the run stored its outcomes).",
      "<b>Recent runs</b>: how the headline metrics moved across the last few runs.",
    ],
    steps: [
      "No data yet? Go to <b>Datasets</b> and generate or upload one.",
      "Replay it from <b>Runs &amp; sweeps</b>.",
      "Come back here to see the result, or open the run for the full breakdown.",
    ],
    terms: [
      ["Recovery success rate", "Share of recoverable transactions the rules resolved correctly without a person."],
      ["Reduction in manual effort", "Share of anomalies handled without opening an exception case."],
    ],
  },
  "/exceptions": {
    title: "Exception queue", section: "Operations",
    lead: "Cases the rules could not settle on their own and that need a person to decide.",
    see: [
      "<b>Filters</b>: choose the run, then narrow by type, priority and open/resolved.",
      "<b>Queue table</b>: one row per case with the rule that raised it and the evidence it saw.",
    ],
    steps: [
      "Pick a run that was started with <b>Store outcomes</b> ticked.",
      "Open a case's transaction to see the full audit trail.",
      "Resolve the case once you have checked it with the partner (analysts and admins).",
    ],
    terms: [
      ["UnknownStatus (R4)", "The partner never gave a final answer within the time limit."],
      ["Mismatch (R8)", "The amount or status differs between our ledger and the partner file."],
      ["Orphan (R7)", "The partner settled a reference we have no record of."],
    ],
  },
  "/transactions": {
    title: "Transactions", section: "Operations",
    lead: "Browse the internal ledger of any dataset, optionally beside what a stored run did to each transaction.",
    see: [
      "<b>Filters</b>: dataset, run, status, scenario, channel, outcome and a reference search.",
      "<b>Table</b>: amount, status and the ground-truth scenario; with a run selected, the final status and the rule that resolved it.",
    ],
    steps: ["Choose a dataset.", "Optionally choose a run to compare outcomes.", "Click a transaction for its partner records and audit trail."],
    terms: [["Scenario", "The ground-truth label the dataset was built with. The engine never sees it; it is used only to score decisions."]],
  },
  "/transactions/[x]/[x]": {
    title: "Transaction detail", section: "Operations",
    lead: "Everything known about one transaction: the ledger row, the matching partner records and, for a run, each action taken and why.",
    see: ["<b>Ledger record</b> and <b>partner records</b> matched by normalised reference.", "<b>Timeline</b> of re-queries, decisions and exceptions for the selected run."],
  },
  "/datasets": {
    title: "Datasets", section: "Testing",
    lead: "Datasets are labelled test data stored in MySQL. You can generate one from a test profile or upload your own CSV files. One dataset can then be replayed under many engine and runtime settings.",
    see: [
      "<b>Generate</b> tab: build synthetic data from a test profile, with an optional custom scenario mix.",
      "<b>Upload CSV</b> tab: download sample files, fill them with your own data and upload them.",
      "<b>Dataset list</b>: every dataset with its size, status, write time and number of runs.",
    ],
    steps: [
      "<b>To generate:</b> pick a profile, a volume and a seed, then press Generate.",
      "<b>To upload:</b> download the sample transactions and partner files, keep the column headers, replace the rows with your own data, then upload both files.",
      "When the status shows <b>ready</b>, press <b>Run</b> to replay it.",
    ],
    terms: [
      ["Test profile", "Named set of conditions: scenario mix, gateway fees and the default runtime conditions."],
      ["Seed", "Starting number of the random generator. The same seed and conditions always give the same data."],
      ["Transactions file", "Your internal ledger: one row per payment, with its ground-truth scenario."],
      ["Partner file", "The gateway's settlement file: one row per settled reference. truth_tx_id links it to a transaction, or is empty for an orphan."],
      ["Business days", "The dates the transactions were made. Generated data starts on the date you pick and can cover up to 31 days; uploaded data keeps its own dates. Each day is reconciled the next morning against that day's settlement file."],
      ["Gateway fees", "What each partner deducts before settling. Used to tell a normal fee deduction from a real amount mismatch."],
    ],
    tip: "For uploads, gateway fees and default runtime conditions start from the profile you pick, and you can change them before uploading. Runtime conditions can also be changed on every run.",
  },
  "/datasets/[x]": {
    title: "Dataset detail", section: "Testing",
    lead: "What is inside one dataset: how its records split by scenario, channel and status, and the runs made on it.",
    see: ["<b>Breakdown charts</b> by scenario, channel and status.", "<b>Partner file</b> summary: on-time vs late (T+2) records, orphans and noisy references.", "<b>Runs</b> made on this dataset."],
  },
  "/profiles": {
    title: "Test profiles", section: "Testing",
    lead: "A profile is a named set of conditions. It fixes how a dataset is generated and which runtime conditions its runs start with.",
    see: ["<b>Built-in profiles</b> (read-only) and your own custom ones.", "<b>Editor</b> for the scenario mix, partner behaviour, gateway fees and runtime conditions."],
    steps: ["Copy a built-in profile under a new name.", "Change the conditions you want to test.", "Use it on the Datasets page."],
  },
  "/experiments": {
    title: "Runs & sweeps", section: "Testing",
    lead: "Replay a stored dataset through the rule engine. A run uses one configuration; a sweep repeats the run across a range of values for one or two parameters.",
    see: ["<b>Run / sweep form</b>: dataset, rule set, engine parameters and runtime conditions.", "<b>Runs table</b>: the headline metrics of every run.", "<b>Sweeps table</b>: parameter sweeps and their progress."],
    steps: [
      "Choose a ready dataset.",
      "Adjust engine parameters (R1–R4) or runtime conditions if needed.",
      "Tick <b>Store outcomes</b> if you want to browse the exception queue and per-transaction outcomes afterwards.",
      "For a sweep, choose a parameter and a list of values, e.g. <code>1, 2, 4, 8</code>.",
    ],
    terms: [
      ["Engine parameters", "How the rules behave: re-query budget and timing, escalation limit, reversal guard, matching options."],
      ["Runtime conditions", "How the outside world behaves during the run: gateway timeouts, partner delays, duplicate scheduler ticks."],
      ["Repeats", "Runs per sweep point with different runtime seeds, to show the spread."],
    ],
  },
  "/runs/[x]": {
    title: "Run detail", section: "Testing",
    lead: "The full result of one run: every metric, the reconciliation summary and the settings that produced it.",
    see: ["<b>Metric tiles</b> and the confusion breakdown per scenario.", "<b>Timings</b>: load, simulation and write.", "<b>Settings</b> used, so the run can be reproduced."],
  },
  "/sweeps/[x]": {
    title: "Sweep detail", section: "Testing",
    lead: "How the metrics change as one parameter (or two, as a grid) changes.",
    see: ["<b>Metric chart</b> across the swept values, with the spread over repeats.", "<b>Table</b> of every run in the sweep."],
  },
  "/compare": {
    title: "Compare runs", section: "Testing",
    lead: "Put any runs side by side, for example the same engine settings on different test profiles, or before and after a rule change.",
    steps: ["Tick the runs to compare.", "Read the table: the best value of each metric is highlighted."],
  },
  "/rules": {
    title: "Rules & settings", section: "Configuration",
    lead: "The rule engine checks rules in priority order and fires the first active rule whose conditions all hold. Admins can edit rules and the default engine settings.",
    terms: [
      ["R1 Re-query status", "Ask the gateway again for a pending transaction, within the re-query budget."],
      ["R2 Confirm success", "Mark the transaction successful once the partner confirms it."],
      ["R3 Reverse confirmed failure", "Refund the customer after enough FAILED confirmations."],
      ["R4 Escalate unknown", "Send to a person when no final answer arrives in time."],
      ["R5–R8 Reconciliation", "Match against the partner file: matched, missing at partner, orphan, mismatch."],
    ],
  },
  "/users": {
    title: "Users", section: "Configuration",
    lead: "Create accounts and set what each person may do.",
    terms: [
      ["Admin", "Everything, including rules, settings and users."],
      ["Analyst", "Generate or upload datasets, run tests and resolve exceptions."],
      ["Viewer", "Read-only access."],
    ],
  },
};

export function guideFor(path: string): Guide | null {
  if (GUIDES[path]) return GUIDES[path];
  const parts = path.split("/").filter(Boolean);
  const key = Object.keys(GUIDES).find((k) => {
    const kp = k.split("/").filter(Boolean);
    return kp.length === parts.length && kp.every((s, i) => s === "[x]" || s === parts[i]);
  });
  return key ? GUIDES[key] : null;
}
