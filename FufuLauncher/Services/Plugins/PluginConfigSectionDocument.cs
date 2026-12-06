/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace FufuLauncher.Services;

internal sealed class PluginConfigSection
{
    public PluginConfigSection(string name) => Name = name;

    public string Name
    {
        get;
    }

    public List<string> Lines
    {
        get;
    } = [];

    public List<string> KeyOrder
    {
        get;
    } = [];

    public Dictionary<string, string> KeyLines
    {
        get;
    } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, string> Values
    {
        get;
    } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class PluginConfigDocument
{
    public List<string> PrefixLines
    {
        get;
    } = [];

    public List<PluginConfigSection> Sections
    {
        get;
    } = [];

    public static PluginConfigDocument Parse(IReadOnlyList<string> lines)
    {
        var document = new PluginConfigDocument();
        PluginConfigSection? current = null;

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (TryParseSectionName(trimmed, out var sectionName))
            {
                current = new PluginConfigSection(sectionName);
                current.Lines.Add(line);
                document.Sections.Add(current);
                continue;
            }

            if (current == null)
            {
                document.PrefixLines.Add(line);
                continue;
            }

            current.Lines.Add(line);
            if (!TryParseKey(trimmed, out var key, out var value))
            {
                continue;
            }

            current.Values[key] = value;
            if (current.KeyLines.TryAdd(key, line))
            {
                current.KeyOrder.Add(key);
            }
        }

        return document;
    }

    public PluginConfigSection? Find(string sectionName) =>
        Sections.FirstOrDefault(section =>
            string.Equals(section.Name, sectionName, StringComparison.OrdinalIgnoreCase));

    public string? GetValue(string sectionName, string key)
    {
        var section = Find(sectionName);
        return section != null && section.Values.TryGetValue(key, out var value) ? value : null;
    }

    public static bool TryParseSectionName(string trimmedLine, out string name)
    {
        name = string.Empty;
        if (trimmedLine.Length < 3 || !trimmedLine.StartsWith('[') || !trimmedLine.EndsWith(']'))
        {
            return false;
        }

        name = trimmedLine[1..^1].Trim();
        return name.Length > 0;
    }

    public static bool TryParseKey(string trimmedLine, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;

        if (trimmedLine.Length == 0 || trimmedLine[0] is ';' or '#' or '[')
        {
            return false;
        }

        var separator = trimmedLine.IndexOf('=');
        if (separator <= 0)
        {
            return false;
        }

        key = trimmedLine[..separator].Trim();
        if (key.Length == 0)
        {
            return false;
        }

        value = trimmedLine[(separator + 1)..].Trim();
        return true;
    }
}

internal sealed class PluginConfigRepairSummary
{
    public int AddedSections
    {
        get;
        set;
    }

    public int RemovedSections
    {
        get;
        set;
    }

    public int AddedKeys
    {
        get;
        set;
    }

    public int RemovedKeys
    {
        get;
        set;
    }

    public bool HasChanges => AddedSections + RemovedSections + AddedKeys + RemovedKeys > 0;

    public int AddedTotal => AddedSections + AddedKeys;

    public int RemovedTotal => RemovedSections + RemovedKeys;
}

internal static class PluginConfigRepair
{
    public static List<string> Repair(PluginConfigBaseline baseline, IReadOnlyList<string> liveLines,
        out PluginConfigRepairSummary summary)
    {
        summary = new PluginConfigRepairSummary();

        var baselineDocument = PluginConfigDocument.Parse(PluginConfigBaseline.SplitLines(baseline.Content));
        var liveDocument = PluginConfigDocument.Parse(liveLines);

        var baselineSections = new Dictionary<string, (PluginConfigSection Section, int Index)>(
            StringComparer.OrdinalIgnoreCase);
        var devBaselineIndex = -1;
        for (var index = 0; index < baselineDocument.Sections.Count; index++)
        {
            var section = baselineDocument.Sections[index];
            baselineSections.TryAdd(section.Name, (section, index));
            if (devBaselineIndex < 0 && string.Equals(section.Name, "DEV", StringComparison.OrdinalIgnoreCase))
            {
                devBaselineIndex = index;
            }
        }

        // 按基准的普通区 / [DEV] / DEV 区严格分区，防止普通配置落在 [DEV] 之后被界面隐藏
        var ordinarySections = new List<RepairedSection>(liveDocument.Sections.Count + 4);
        RepairedSection? devSection = null;
        var devZoneSections = new List<RepairedSection>();

        foreach (var section in liveDocument.Sections)
        {
            if (!baselineSections.TryGetValue(section.Name, out var baselineEntry))
            {
                summary.RemovedSections++;
                continue;
            }

            var (baselineSection, baselineIndex) = baselineEntry;
            var kept = new List<string>(section.Lines.Count);
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            kept.Add(section.Lines[0]);

            for (var index = 1; index < section.Lines.Count; index++)
            {
                var line = section.Lines[index];
                if (PluginConfigDocument.TryParseKey(line.Trim(), out var key, out _))
                {
                    if (!baselineSection.Values.ContainsKey(key) || !present.Add(key))
                    {
                        summary.RemovedKeys++;
                        continue;
                    }
                }

                kept.Add(line);
            }

            var insertAt = kept.Count;
            while (insertAt > 1 && string.IsNullOrWhiteSpace(kept[insertAt - 1]))
            {
                insertAt--;
            }

            var additions = new List<string>();
            foreach (var key in baselineSection.KeyOrder)
            {
                if (present.Contains(key))
                {
                    continue;
                }

                additions.Add(baselineSection.KeyLines[key]);
                summary.AddedKeys++;
            }

            if (additions.Count > 0)
            {
                kept.InsertRange(insertAt, additions);
            }

            var repaired = new RepairedSection(section.Name, baselineIndex, kept, false);
            if (devBaselineIndex >= 0 && baselineIndex == devBaselineIndex)
            {
                devSection = repaired;
            }
            else if (devBaselineIndex >= 0 && baselineIndex > devBaselineIndex)
            {
                devZoneSections.Add(repaired);
            }
            else
            {
                ordinarySections.Add(repaired);
            }
        }

        var liveSectionNames = new HashSet<string>(liveDocument.Sections.Select(section => section.Name),
            StringComparer.OrdinalIgnoreCase);

        var ordinaryEndIndex = devBaselineIndex >= 0 ? devBaselineIndex : baselineDocument.Sections.Count;
        for (var baselineIndex = 0; baselineIndex < baselineDocument.Sections.Count; baselineIndex++)
        {
            var section = baselineDocument.Sections[baselineIndex];
            if (liveSectionNames.Contains(section.Name))
            {
                continue;
            }

            var repaired = new RepairedSection(section.Name, baselineIndex, [.. section.Lines], true);
            if (devBaselineIndex >= 0 && baselineIndex == devBaselineIndex)
            {
                devSection = repaired;
            }
            else if (devBaselineIndex >= 0 && baselineIndex > devBaselineIndex)
            {
                var targetIndex = FindInsertionIndex(
                    devZoneSections, baselineDocument.Sections, baselineIndex, baselineDocument.Sections.Count);
                devZoneSections.Insert(targetIndex, repaired);
            }
            else
            {
                var targetIndex = FindInsertionIndex(
                    ordinarySections, baselineDocument.Sections, baselineIndex, ordinaryEndIndex);
                ordinarySections.Insert(targetIndex, repaired);
            }

            summary.AddedSections++;
        }

        var orderedSections = new List<RepairedSection>(
            ordinarySections.Count + devZoneSections.Count + (devSection != null ? 1 : 0));
        orderedSections.AddRange(ordinarySections);
        if (devSection != null)
        {
            orderedSections.Add(devSection);
        }

        orderedSections.AddRange(devZoneSections);

        var output = new List<string>(liveLines.Count + 16);
        output.AddRange(liveDocument.PrefixLines);

        for (var index = 0; index < orderedSections.Count; index++)
        {
            var section = orderedSections[index];
            if ((index > 0 || section.IsAdded) && output.Count > 0 && !string.IsNullOrWhiteSpace(output[^1]) &&
                section.Lines.Count > 0 && !string.IsNullOrWhiteSpace(section.Lines[0]))
            {
                output.Add(string.Empty);
            }

            output.AddRange(section.Lines);
        }

        return output;
    }

    private static int FindInsertionIndex(
        List<RepairedSection> sections,
        IReadOnlyList<PluginConfigSection> baselineSections,
        int missingBaselineIndex,
        int partitionEndBaselineIndex)
    {
        // 已补回且基准索引更小的段落必须保持在当前段落之前，防止乱序文件下补回段反序
        var minIndex = 0;
        for (var index = 0; index < sections.Count; index++)
        {
            if (sections[index].IsAdded && sections[index].BaselineIndex < missingBaselineIndex)
            {
                minIndex = index + 1;
            }
        }

        if (minIndex >= sections.Count)
        {
            return sections.Count;
        }

        for (var nextIndex = missingBaselineIndex + 1; nextIndex < partitionEndBaselineIndex; nextIndex++)
        {
            var nextName = baselineSections[nextIndex].Name;
            var existingIndex = sections.FindIndex(minIndex, section =>
                string.Equals(section.Name, nextName, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
            {
                return existingIndex;
            }
        }

        return sections.Count;
    }

    private sealed record RepairedSection(string Name, int BaselineIndex, List<string> Lines, bool IsAdded);
}