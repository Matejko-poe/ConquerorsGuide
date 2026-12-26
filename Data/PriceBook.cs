using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ConquerorsGuide;

/// <summary>Prices in Divine Orbs from the files the Ninja Price plugin downloads. Its bridge prices entities and base types only, not uniques by name.</summary>
public sealed class PriceBook
{
    private Dictionary<string, double> _prices = [];
    public double ExaltsPerDivine { get; private set; }
    public DateTime Updated { get; private set; }
    public int Count => _prices.Count;

    public double Get(string name) => _prices.GetValueOrDefault(name);

    public static PriceBook Load(string folder)
    {
        var book = new PriceBook();
        if (!Directory.Exists(folder)) return book;
        var prices = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            JObject root;
            try { root = JObject.Parse(File.ReadAllText(file)); }
            catch (Exception e) when (e is IOException or Newtonsoft.Json.JsonException) { continue; } // being rewritten right now
            if ((string?)root["core"]?["primary"] != "divine" || root["lines"] is not JArray lines) continue;
            if (Path.GetFileName(file) == "Currency.json") book.ExaltsPerDivine = (double?)root["core"]?["rates"]?["exalted"] ?? 0;
            var names = (root["items"] as JArray ?? []).Where(x => x["id"] != null).GroupBy(x => x["id"]!.ToString()).ToDictionary(g => g.Key, g => (string?)g.First()["name"]);
            foreach (var line in lines)
            {
                var name = (string?)line["name"] ?? names.GetValueOrDefault(line["id"]?.ToString() ?? "");
                var value = (double?)line["primaryValue"] ?? 0;
                // Uniques come once per variant: the cheapest is what a random drop is worth at least.
                if (name != null && value > 0) prices[name] = prices.TryGetValue(name, out var old) ? Math.Min(old, value) : value;
            }
            var written = File.GetLastWriteTime(file);
            if (written > book.Updated) book.Updated = written;
        }
        book._prices = prices;
        return book;
    }
}
