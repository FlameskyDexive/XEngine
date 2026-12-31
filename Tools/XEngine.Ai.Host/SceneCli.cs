using System.Globalization;
using System.Text.Json.Nodes;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host;

/// <summary>
/// Terminal commands for the live scene tools. <c>object move Lamp 0,1,0 --by</c> becomes
/// <c>tool call runtime_object_transform --args {"target":"Lamp","position":"0,1,0","relative":true}</c>,
/// so terminal and MCP share one implementation.
/// </summary>
internal static class SceneCli
{
    // Positionals and options name the tool argument. "option=argument" renames an option, ":kind" gives
    // its type (text by default) and "?" marks an optional positional.
    private sealed record Command(string Tool, string Positionals = "", string Options = "", string Fixed = "{}");

    private static readonly Dictionary<string, Command> s_commands = new(StringComparer.Ordinal)
    {
        ["scene tree"] = new("runtime_scene_query", "parent?", "name component tag depth:int active=activeOnly:flag offset:int limit:int"),
        ["scene info"] = new("runtime_scene_file", Fixed: """{"action":"info"}"""),
        ["scene save"] = new("runtime_scene_file", Fixed: """{"action":"save"}"""),
        ["scene save-as"] = new("runtime_scene_file", "path", "overwrite:flag", """{"action":"save_as"}"""),
        ["scene open"] = new("runtime_scene_file", "path", "discard:flag", """{"action":"open"}"""),
        ["scene new"] = new("runtime_scene_file", "", "discard:flag", """{"action":"new"}"""),

        ["prefab info"] = new("runtime_prefab_file", Fixed: """{"action":"info"}"""),
        ["prefab create"] = new("runtime_prefab_file", "target path", Fixed: """{"action":"create"}"""),
        ["prefab open"] = new("runtime_prefab_file", "path", Fixed: """{"action":"open"}"""),
        ["prefab save"] = new("runtime_prefab_file", Fixed: """{"action":"save"}"""),
        ["prefab close"] = new("runtime_prefab_file", "", "discard:flag", """{"action":"close"}"""),

        ["object get"] = new("runtime_object_get", "target", "component"),
        ["object create"] = new("runtime_object_create", "name?", "shape prefab parent position rotation scale size components:list index:int"),
        ["object set"] = new("runtime_object_modify", "target",
            "name enabled:bool static=isStatic:bool tag layer parent index:int keep-world=keepWorldPosition:bool children=includeChildren:flag"),
        ["object move"] = new("runtime_object_transform", "target position", "by=relative:flag world:flag"),
        ["object rotate"] = new("runtime_object_transform", "target rotation", "by=relative:flag world:flag"),
        ["object scale"] = new("runtime_object_transform", "target scale", "by=relative:flag"),
        ["object rect"] = new("runtime_object_transform", "target",
            "position size size-delta=sizeDelta anchor-min=anchorMin anchor-max=anchorMax pivot rotation scale by=relative:flag"),
        ["object duplicate"] = new("runtime_object_duplicate", "target", "name"),
        ["object delete"] = new("runtime_object_delete", "target"),

        ["component list"] = new("runtime_component_types", "filter?"),
        ["component get"] = new("runtime_object_get", "target component"),
        ["component add"] = new("runtime_component_add", "target component values?"),
        ["component set"] = new("runtime_component_set", "target component values"),
        ["component remove"] = new("runtime_component_remove", "target component"),

        ["undo history"] = new("runtime_undo", Fixed: """{"action":"history"}"""),
        ["undo"] = new("runtime_undo", "steps?", Fixed: """{"action":"undo"}"""),
        ["redo"] = new("runtime_undo", "steps?", Fixed: """{"action":"redo"}"""),

        ["view get"] = new("runtime_scene_view", Fixed: """{"action":"get"}"""),
        ["view frame"] = new("runtime_scene_view", "target?", Fixed: """{"action":"frame"}"""),
        ["view set"] = new("runtime_scene_view", "", "position look-at=lookAt", """{"action":"set"}"""),
        ["view screenshot"] = new("runtime_panel_screenshot", "", "width:int height:int",
            """{"panelType":"XEngine.Editor.GUI.Panels.SceneViewPanel"}"""),

        ["batch"] = new("runtime_batch", "steps", "description"),
    };

    private static readonly string[] s_globalOptions =
        ["--project", "-p", "--edition", "--engine-root", "--editor", "--graphics", "--editor-mode", "--timeout"];

    /// <summary>Expand the scene command at <paramref name="index"/>. Null when it is a different command.</summary>
    public static string[]? Expand(string[] args, int index)
    {
        string verb = args[index];
        string[] actions = [.. s_commands.Keys.Where(key => key.Split(' ')[0] == verb)];
        if (actions.Length == 0) return null;

        string name = $"{verb} {args.ElementAtOrDefault(index + 1)}";
        int next = index + 2;
        if (!s_commands.TryGetValue(name, out Command? command))
        {
            name = verb;
            next = index + 1;
            if (!s_commands.TryGetValue(name, out command)) throw Invalid($"Use {string.Join(", ", actions)}.");
        }

        string[] positionals = Words(command.Positionals);
        var arguments = JsonNode.Parse(command.Fixed)!.AsObject();
        var global = new List<string>();
        int position = 0;
        for (; next < args.Length; next++)
        {
            string arg = args[next];
            if (s_globalOptions.Contains(arg))
            {
                global.Add(arg);
                global.Add(Value(args, ref next));
            }
            // Coordinates may start with a minus sign; only a double dash starts an option.
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                string option = arg[2..];
                string[] options = Words(command.Options);
                string spec = options.FirstOrDefault(o => o.Split('=', ':')[0] == option)
                    ?? throw Invalid($"Unknown option '{arg}' for '{name}'. {(options.Length == 0 ? "It has none" : "Available: --" + string.Join(", --", options.Select(o => o.Split('=', ':')[0])))}.");
                string kind = spec.Split(':').ElementAtOrDefault(1) ?? "text";
                string argument = spec.Split(':')[0].Split('=')[^1];
                arguments[argument] = kind == "flag" ? JsonValue.Create(true) : Convert(Value(args, ref next), kind, arg);
            }
            else if (position < positionals.Length)
            {
                string argument = positionals[position].TrimEnd('?');
                switch (argument)
                {
                    // Takes the rest of the arguments, so the position stays.
                    case "values":
                        AddValue(arguments, arg);
                        continue;
                    case "steps" when verb == "batch":
                        ReadBatch(arguments, arg);
                        break;
                    default:
                        arguments[argument] = Convert(arg, argument == "steps" ? "int" : "text", argument);
                        break;
                }
                position++;
            }
            else throw Invalid($"Unexpected argument '{arg}' for '{name}'.");
        }

        string? missing = positionals.Skip(position).FirstOrDefault(p => !p.EndsWith('?') && !arguments.ContainsKey(p));
        if (missing != null)
            throw Invalid($"Usage: xengine {name} {string.Join(' ', positionals.Select(Usage))}");
        return [.. args[..index], .. global, "tool", "call", command.Tool, "--args", arguments.ToJsonString()];
    }

    /// <summary>NAME=VALUE. The value is JSON when it parses as JSON, otherwise text.</summary>
    private static void AddValue(JsonObject arguments, string text)
    {
        int separator = text.IndexOf('=');
        if (separator <= 0) throw Invalid($"Expected NAME=VALUE, got '{text}'.");
        string value = text[(separator + 1)..];
        JsonNode? node;
        try { node = JsonNode.Parse(value); }
        catch (JsonException) { node = JsonValue.Create(value); }
        if (arguments["values"] is not JsonObject values) arguments["values"] = values = [];
        values[text[..separator]] = node;
    }

    private static void ReadBatch(JsonObject arguments, string file)
    {
        try { arguments["steps"] = JsonNode.Parse(file == "-" ? Console.In.ReadToEnd() : File.ReadAllText(file)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw Invalid($"Cannot read batch steps from '{file}': {ex.Message}");
        }
    }

    private static JsonNode Convert(string value, string kind, string name) => kind switch
    {
        "int" => int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number)
            ? JsonValue.Create(number) : throw Invalid($"{name} expects a whole number, got '{value}'."),
        "bool" => bool.TryParse(value, out bool flag)
            ? JsonValue.Create(flag) : throw Invalid($"{name} expects true or false, got '{value}'."),
        "list" => new JsonArray([.. value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(item => JsonValue.Create(item))]),
        _ => JsonValue.Create(value),
    };

    private static string Value(string[] args, ref int index)
        => ++index < args.Length && !args[index].StartsWith("--", StringComparison.Ordinal)
            ? args[index] : throw Invalid($"Missing value for {args[index - 1]}.");

    private static string Usage(string positional) => positional.TrimEnd('?') switch
    {
        "values" => positional.EndsWith('?') ? "[NAME=VALUE ...]" : "NAME=VALUE ...",
        "component" => "TYPE",
        "steps" => "FILE|-",
        "position" or "rotation" or "scale" => "x,y,z",
        string name => positional.EndsWith('?') ? $"[{name.ToUpperInvariant()}]" : name.ToUpperInvariant(),
    };

    private static string[] Words(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static EditorFailure Invalid(string message) => new(AiError.Codes.InvalidArguments, "parse", message);
}
