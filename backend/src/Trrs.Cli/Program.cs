using System.Diagnostics;
using Trrs.Core;

// Offline runner: generates a dataset in memory from a built-in profile and runs it once.
// Usage: dotnet run -- [profile] [volume] [seed] [days] [first-day yyyy-MM-dd]     or     dotnet run -- selftest
if (args.Length > 0 && args[0] == "selftest") return SelfTests.Run();
string profileName = args.Length > 0 ? args[0] : "baseline";
var profile = BuiltInProfiles.All().FirstOrDefault(p => p.Name == profileName)
              ?? throw new ArgumentException($"Unknown profile '{profileName}'. Known: {string.Join(", ", BuiltInProfiles.All().Select(p => p.Name))}");
if (args.Length > 1) profile.Dataset.Volume = int.Parse(args[1]);
if (args.Length > 2) { profile.Dataset.Seed = int.Parse(args[2]); profile.Runtime.Seed = int.Parse(args[2]); }
if (args.Length > 3) profile.Dataset.Days = int.Parse(args[3]);
if (args.Length > 4) profile.Dataset.BusinessDay = args[4];

var sw = Stopwatch.StartNew();
var data = DataGenerator.Generate(profile.Dataset);
Console.WriteLine($"Generated {data.Transactions.Count:N0} transactions and {data.Partner.Count:N0} partner records in {sw.ElapsedMilliseconds:N0} ms");
sw.Restart();
var sim = new Simulator(data, profile.Runtime, profile.Engine, RuleCatalogue.Default());
sim.Run();
var r = Evaluator.Score(sim);
Console.WriteLine($"Business days: {data.Transactions.Min(t => t.CreatedAt):yyyy-MM-dd} to {data.Transactions.Max(t => t.CreatedAt):yyyy-MM-dd}; last reconciliation at {sim.ReconAt:yyyy-MM-dd HH:mm}");
Console.WriteLine($"Run took {sw.ElapsedMilliseconds:N0} ms (engine {r.EngineMs:N0} ms, recon {r.ReconMs:N0} ms)");
Console.WriteLine($"RSR {r.RSR:F2}%  ReconF1 {r.ReconF1:F2}%  P {r.ReconPrecision:F2}  R {r.ReconRecall:F2}  ExceptionPrecision {r.ExceptionPrecision:F2}%  PRMI {r.PRMI:F2}%");
Console.WriteLine($"MTRT {r.MtrtMinutes:F1} min  WrongReversals {r.WrongReversals}  Exceptions {r.ExceptionsRaised:N0}  Queries {r.StatusQueries:N0}  Audit {r.AuditEntries:N0}");
return 0;
