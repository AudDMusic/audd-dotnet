using AudD;

var token = Environment.GetEnvironmentVariable("AUDD_API_TOKEN") ?? "test";
var url = args.Length > 0 ? args[0] : "https://audd.tech/example.mp3";

await using var audd = new AudD.AudD(token);
// Recognize at most one 12-second chunk while you try it out.
var matches = await audd.RecognizeEnterpriseAsync(url, limit: 1);
if (matches.Count == 0)
{
    Console.WriteLine("No matches.");
    return 1;
}
foreach (var m in matches)
{
    // StartSeconds: where the song starts in your file, in seconds
    Console.WriteLine($"{m.StartSeconds} s  {m.Artist} - {m.Title}");
}
return 0;
