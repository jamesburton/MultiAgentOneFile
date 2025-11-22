#!/usr/bin/env dotnet
#:sdk Microsoft.NET.Sdk

// NuGet packages for Azure OpenAI + Microsoft Agent Framework
#:package Azure.AI.OpenAI@*
#:package Azure.Identity@*
#:package Microsoft.Agents.AI.OpenAI@1.0.0-preview.*

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Agents.AI;
using OpenAI;          // Needed for the CreateAIAgent extension method
using OpenAI.Chat;     // Provides the ChatClient type

// ---------- Top-level entrypoint MUST come before any type declarations ----------
await AgentsApp.RunAsync(args);

// ---------- Records / types ----------

internal sealed record AgentDefinition(
    string Name,
    string Description,
    string Instructions,
    string? PlanPath,
    IReadOnlyList<string> McpServers,
    string AgentFilePath,
    string? Model,
    IReadOnlyList<string> CallableAgents
);

internal sealed record McpServerInfo(
    string Name,
    string? Url,
    string? Command,
    string? Transport
);

internal sealed record McpConfig(
    IReadOnlyDictionary<string, McpServerInfo> Servers
);

// ---------- Implementation ----------

internal static class AgentsApp
{
    private const string DefaultAgentsDirName = ".agents";
    private const string AgentsFileName = "AGENTS.md";
    private const string PlansFileName = "PLANS.md";

    public static async Task RunAsync(string[] args)
    {
        var root = FindRepoRoot(Directory.GetCurrentDirectory());
        if (root is null)
        {
            Console.Error.WriteLine("Could not find repository root (AGENTS.md or .agents). Using current directory.");
            root = Directory.GetCurrentDirectory();
        }

        var globalAgentsMd = ReadFileIfExists(Path.Combine(root, AgentsFileName));
        var globalPlansMd = ReadFileIfExists(Path.Combine(root, PlansFileName));
        var mcpConfig = TryLoadMcpConfig(root);

        if (args.Length == 0)
        {
            await RunInteractiveAsync(root, globalAgentsMd, globalPlansMd, mcpConfig);
            return;
        }

        var command = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();

        switch (command)
        {
            case "list":
                await ListAgentsAsync(root, globalAgentsMd, globalPlansMd, mcpConfig);
                break;

            case "run":
                await RunAgentCommandAsync(root, globalAgentsMd, globalPlansMd, mcpConfig, rest);
                break;

            case "new-agent":
                await NewAgentCommandAsync(root, globalAgentsMd, globalPlansMd, rest);
                break;

            case "new-plan":
                await NewPlanCommandAsync(root, rest);
                break;

            case "help":
            case "-h":
            case "--help":
                PrintUsage(root);
                break;

            default:
                Console.Error.WriteLine($"Unknown command '{command}'.");
                PrintUsage(root);
                break;
        }
    }

    // ---------- CLI commands ----------

    private static void PrintUsage(string root)
    {
        Console.WriteLine("AgentsTool.cs - single-file agent helper");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  dotnet run --file AgentsTool.cs -- list");
        Console.WriteLine("  dotnet run --file AgentsTool.cs -- run <agent-name> --prompt \"...\"");
        Console.WriteLine("  dotnet run --file AgentsTool.cs -- new-agent --name <name> --description \"...\" --prompt \"...\"");
        Console.WriteLine("  dotnet run --file AgentsTool.cs -- new-plan <agent-name>");
        Console.WriteLine("  dotnet run --file AgentsTool.cs -- delegate <source-agent> <target-agent> --prompt \"...\"");
        Console.WriteLine("  dotnet run --file AgentsTool.cs            (interactive REPL mode)");
        Console.WriteLine();
        Console.WriteLine("Environment variables (required):");
        Console.WriteLine("  AGENT_TOOL_AOAI_ENDPOINT   e.g. https://<resource>.openai.azure.com");
        Console.WriteLine("  AGENT_TOOL_AOAI_DEPLOYMENT e.g. gpt-4o-mini");
        Console.WriteLine();
        Console.WriteLine($"Repo root: {root}");
    }

    private static async Task ListAgentsAsync(
        string root,
        string? globalAgentsMd,
        string? globalPlansMd,
        McpConfig? mcpConfig)
    {
        var agents = DiscoverAgents(root);
        if (agents.Count == 0)
        {
            Console.WriteLine("No agents found under .agents/");
            return;
        }

        Console.WriteLine($"Found {agents.Count} agent(s):");
        Console.WriteLine();

        foreach (var agent in agents.OrderBy(a => a.Name))
        {
            Console.WriteLine($"- Name       : {agent.Name}");
            Console.WriteLine($"  Description: {agent.Description}");
            Console.WriteLine($"  File       : {agent.AgentFilePath}");
            if (!string.IsNullOrWhiteSpace(agent.Model))
            {
                var providerInfo = agent.Model.Contains('@') ? agent.Model.Split('@').Last() : "azure";
                Console.WriteLine($"  Model      : {agent.Model} (provider: {providerInfo})");
            }
            if (agent.CallableAgents.Count > 0)
            {
                Console.WriteLine($"  Can Call   : {string.Join(", ", agent.CallableAgents)}");
            }

            if (agent.PlanPath is not null)
            {
                Console.WriteLine($"  Plan       : {agent.PlanPath}");
            }

            if (agent.McpServers.Count > 0)
            {
                Console.WriteLine($"  MCP        : {string.Join(", ", agent.McpServers)}");

                if (mcpConfig is not null)
                {
                    var resolved = agent.McpServers
                        .Select(s =>
                            mcpConfig.Servers.TryGetValue(s, out var info)
                                ? $"{s} ({info.Url ?? info.Command ?? "configured"})"
                                : $"{s} (not configured)")
                        .ToArray();
                    Console.WriteLine($"  MCP Config : {string.Join("; ", resolved)}");
                }
            }

            Console.WriteLine();
        }

        await Task.CompletedTask;
    }

    private static async Task RunAgentCommandAsync(
        string root,
        string? globalAgentsMd,
        string? globalPlansMd,
        McpConfig? mcpConfig,
        string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: run <agent-name> --prompt \"...\"");
            return;
        }

        var agentName = args[0];
        var prompt = ParseOptionValue(args.Skip(1).ToArray(), "--prompt") ?? string.Join(" ", args.Skip(1));

        if (string.IsNullOrWhiteSpace(prompt))
        {
            Console.Error.WriteLine("No prompt provided. Use --prompt \"...\".");
            return;
        }

        var agents = DiscoverAgents(root);
        var agentDef = agents.FirstOrDefault(a =>
            string.Equals(a.Name, agentName, StringComparison.OrdinalIgnoreCase));

        if (agentDef is null)
        {
            Console.Error.WriteLine($"Agent '{agentName}' not found under {DefaultAgentsDirName}/.");
            return;
        }

        var instructions = BuildInstructions(agentDef, globalAgentsMd, globalPlansMd, mcpConfig);
        var modelRaw = agentDef.Model;
        string? provider = null;
        string? providerModel = null;
        if (!string.IsNullOrWhiteSpace(modelRaw) && modelRaw.Contains('@'))
        {
            var parts = modelRaw.Split('@');
            providerModel = parts[0];
            provider = parts[1];
        }

        if (provider?.Equals("ollama", StringComparison.OrdinalIgnoreCase) == true)
        {
            Console.WriteLine($"Running agent '{agentDef.Name}' with Ollama model '{providerModel}'...");
            Console.WriteLine();
            var ollamaResponse = await RunWithOllamaAsync(providerModel!, instructions, prompt);
            Console.WriteLine(ollamaResponse);
            return;
        }

        var chatClient = CreateChatClient();
        var agent = chatClient.CreateAIAgent(
            instructions: instructions,
            name: agentDef.Name
        );

        Console.WriteLine($"Running agent '{agentDef.Name}'...");
        Console.WriteLine();

        var response = await agent.RunAsync(prompt);
        Console.WriteLine(response?.ToString());
    }

    private static async Task NewAgentCommandAsync(
        string root,
        string? globalAgentsMd,
        string? globalPlansMd,
        string[] args)
    {
        var name = ParseOptionValue(args, "--name");
        var description = ParseOptionValue(args, "--description");
        var designPrompt = ParseOptionValue(args, "--prompt");

        if (string.IsNullOrWhiteSpace(name))
        {
            Console.Write("Enter new agent name: ");
            name = Console.ReadLine() ?? string.Empty;
        }

        name = name!.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            Console.Error.WriteLine("Agent name cannot be empty.");
            return;
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            Console.Write("Enter short description for the agent: ");
            description = Console.ReadLine() ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(designPrompt))
        {
            Console.Write("Enter a brief description of what this agent should do: ");
            designPrompt = Console.ReadLine() ?? string.Empty;
        }

        var slug = Slugify(name);
        var agentDir = Path.Combine(root, DefaultAgentsDirName, slug);
        var agentFilePath = Path.Combine(agentDir, "AGENT.md");

        Directory.CreateDirectory(agentDir);

        if (File.Exists(agentFilePath))
        {
            Console.Write($"AGENT.md already exists at {agentFilePath}. Overwrite? [y/N] ");
            var overwrite = Console.ReadLine();
            if (!string.Equals(overwrite, "y", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Aborting new-agent.");
                return;
            }
        }

        var chatClient = CreateChatClient();
        while (true)
        {
            var draft = await GenerateAgentMarkdownAsync(
                chatClient,
                name!,
                description!,
                designPrompt!,
                globalAgentsMd,
                globalPlansMd);

            Console.WriteLine();
            Console.WriteLine("Generated AGENT.md:");
            Console.WriteLine(new string('-', 40));
            PrintPreview(draft, 40);
            Console.WriteLine(new string('-', 40));
            Console.Write("Accept this AGENT.md? [y]es / [n]o / [r]etry with new description: ");
            var choice = (Console.ReadLine() ?? string.Empty).Trim().ToLowerInvariant();

            if (choice is "y" or "yes")
            {
                await File.WriteAllTextAsync(agentFilePath, draft, Encoding.UTF8);
                Console.WriteLine($"Agent '{name}' created at {agentFilePath}.");

                // Optionally scaffold a PLAN.md based on template.
                var templatePlan = Path.Combine(root, DefaultAgentsDirName, "_template", "PLAN.md");
                if (File.Exists(templatePlan))
                {
                    var planPath = Path.Combine(agentDir, "PLAN.md");
                    if (!File.Exists(planPath))
                    {
                        var template = await File.ReadAllTextAsync(templatePlan);
                        template = template
                            .Replace("{{PLAN_NAME}}", $"{name} initial plan")
                            .Replace("{{AGENT_NAME}}", name)
                            .Replace("{{DATE_CREATED}}", DateTime.UtcNow.ToString("yyyy-MM-dd"));
                        await File.WriteAllTextAsync(planPath, template, Encoding.UTF8);
                        Console.WriteLine($"Scaffolded PLAN.md from template at {planPath}.");
                    }
                }

                return;
            }

            if (choice is "n" or "no")
            {
                Console.WriteLine("Aborting new-agent without creating any files.");
                return;
            }

            if (choice is "r" or "retry")
            {
                Console.Write("Enter a new description / design prompt for this agent: ");
                designPrompt = Console.ReadLine() ?? designPrompt;
                continue;
            }

            Console.WriteLine("Unrecognised choice, please enter y / n / r.");
        }
    }

    private static async Task NewPlanCommandAsync(string root, string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: new-plan <agent-name>");
            return;
        }

        var agentName = args[0];
        var slug = Slugify(agentName);
        var agentDir = Path.Combine(root, DefaultAgentsDirName, slug);
        var planPath = Path.Combine(agentDir, "PLAN.md");

        Directory.CreateDirectory(agentDir);

        if (File.Exists(planPath))
        {
            Console.Write($"PLAN.md already exists at {planPath}. Overwrite? [y/N] ");
            var overwrite = Console.ReadLine();
            if (!string.Equals(overwrite, "y", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Aborting new-plan.");
                return;
            }
        }

        var templatePlan = Path.Combine(root, DefaultAgentsDirName, "_template", "PLAN.md");
        string content;
        if (File.Exists(templatePlan))
        {
            content = await File.ReadAllTextAsync(templatePlan);
            content = content
                .Replace("{{PLAN_NAME}}", $"{agentName} plan")
                .Replace("{{AGENT_NAME}}", agentName)
                .Replace("{{DATE_CREATED}}", DateTime.UtcNow.ToString("yyyy-MM-dd"));
        }
        else
        {
            content = "# Plan\n\nThis is a new plan for agent " + agentName + ".\n";
        }

        await File.WriteAllTextAsync(planPath, content, Encoding.UTF8);
        Console.WriteLine($"PLAN.md created at {planPath}.");
    }

    // ---------- Agent discovery & instruction building ----------

    private static List<AgentDefinition> DiscoverAgents(string root)
    {
        var agentsDir = Path.Combine(root, DefaultAgentsDirName);
        var result = new List<AgentDefinition>();

        if (!Directory.Exists(agentsDir))
        {
            return result;
        }

        foreach (var dir in Directory.GetDirectories(agentsDir))
        {
            var dirName = Path.GetFileName(dir);
            if (string.Equals(dirName, "_template", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var agentFile = Path.Combine(dir, "AGENT.md");
            var planFile = Path.Combine(dir, "PLAN.md");

            if (!File.Exists(agentFile))
            {
                // If there's no AGENT.md but there is a PLAN.md, construct a minimal agent from the plan.
                if (File.Exists(planFile))
                {
                    var planText = File.ReadAllText(planFile);
                    var name = dirName;
                    var description = $"Auto-generated agent from plan at {planFile}.";
                    var instructions = planText;
                    result.Add(new AgentDefinition(
                        name,
                        description,
                        instructions,
                        planFile,
                        Array.Empty<string>(),
                        agentFile,
                        null,
                        Array.Empty<string>()
                    ));
                }

                continue;
            }

            var text = File.ReadAllText(agentFile);
            var (meta, body) = ParseFrontMatter(text);

            var nameValue = meta.TryGetValue("name", out var n) && !string.IsNullOrWhiteSpace(n)
                ? n.Trim()
                : dirName;

            var descriptionValue = meta.TryGetValue("description", out var d)
                ? d.Trim()
                : $"Agent defined in {agentFile}.";

            var mcpServers = ParseMcpServers(meta);
            var modelValue = meta.TryGetValue("model", out var m) ? m.Trim() : null;
            var callable = ParseList(meta, "canCall");

            var def = new AgentDefinition(
                nameValue,
                descriptionValue,
                body.Trim(),
                File.Exists(planFile) ? planFile : null,
                mcpServers,
                agentFile,
                modelValue,
                callable
            );

            result.Add(def);
        }

        return result;
    }

    private static string BuildInstructions(
        AgentDefinition def,
        string? globalAgentsMd,
        string? globalPlansMd,
        McpConfig? mcpConfig)
    {
        var sb = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(globalAgentsMd))
        {
            sb.AppendLine("# Repository Agent Guidelines");
            sb.AppendLine(globalAgentsMd.Trim());
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(globalPlansMd))
        {
            sb.AppendLine("# ExecPlan Guidance (Summary)");
            sb.AppendLine(globalPlansMd.Trim());
            sb.AppendLine();
        }

        if (def.McpServers.Count > 0)
        {
            sb.AppendLine("## Available MCP Servers");
            sb.AppendLine("The user may have configured the following MCP servers. Use them where appropriate, but do not assume they are always available.");
            sb.AppendLine();

            foreach (var name in def.McpServers)
            {
                if (mcpConfig is not null && mcpConfig.Servers.TryGetValue(name, out var info))
                {
                    if (!string.IsNullOrWhiteSpace(info.Url))
                    {
                        sb.AppendLine($"- `{name}`: remote server at `{info.Url}`");
                    }
                    else if (!string.IsNullOrWhiteSpace(info.Command))
                    {
                        sb.AppendLine($"- `{name}`: local server via command `{info.Command}` (transport: {info.Transport ?? "unspecified"})");
                    }
                    else
                    {
                        sb.AppendLine($"- `{name}`: configured MCP server (details not specified).");
                    }
                }
                else
                {
                    sb.AppendLine($"- `{name}`: expected by this agent, but not configured in the current MCP config.");
                }
            }

            sb.AppendLine();
        }

        sb.AppendLine("# Agent-Specific Instructions");
        sb.AppendLine(def.Instructions.Trim());

        return sb.ToString();
    }

    // ---------- Designer agent ----------

    private static async Task<string> GenerateAgentMarkdownAsync(
        ChatClient chatClient,
        string agentName,
        string description,
        string designPrompt,
        string? globalAgentsMd,
        string? globalPlansMd)
    {
        var sb = new StringBuilder();

        sb.AppendLine("You are an expert at writing AGENT.md files for AI coding agents.");
        sb.AppendLine("The repository uses the following global configuration for agents (if any):");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(globalAgentsMd))
        {
            sb.AppendLine("```markdown");
            sb.AppendLine(globalAgentsMd.Trim());
            sb.AppendLine("```");
        }
        else
        {
            sb.AppendLine("_No AGENTS.md provided._");
        }

        sb.AppendLine();
        sb.AppendLine("The repository uses ExecPlans as described here (if any):");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(globalPlansMd))
        {
            sb.AppendLine("```markdown");
            sb.AppendLine(globalPlansMd.Trim());
            sb.AppendLine("```");
        }
        else
        {
            sb.AppendLine("_No PLANS.md provided._");
        }

        sb.AppendLine();
        sb.AppendLine("Create a complete `AGENT.md` file in Markdown for a new agent with:");
        sb.AppendLine($"- name: {agentName}");
        sb.AppendLine($"- description: {description}");
        sb.AppendLine("The agent should be suitable for this repository and follow any relevant guidelines above.");
        sb.AppendLine();
        sb.AppendLine("Format requirements:");
        sb.AppendLine("- Start with YAML frontmatter delimited by `---` on its own line.");
        sb.AppendLine("- Include at least the keys: `name`, `description`, and `model`.");
        sb.AppendLine("- Optionally include `mcpServers` as a list (e.g., `[ \"github\", \"filesystem\" ]`).");
        sb.AppendLine("- After the frontmatter, include headings and sections describing the agent's behaviour.");
        sb.AppendLine("- Return only the markdown contents of AGENT.md. Do not add any extra commentary.");
        sb.AppendLine();
        sb.AppendLine("Additional design prompt / behaviour description:");
        sb.AppendLine(designPrompt);

        var designerAgent = chatClient.CreateAIAgent(
            instructions: "You generate AGENT.md files exactly as requested, with valid YAML frontmatter and Markdown body.",
            name: "agent-md-designer"
        );

        var response = await designerAgent.RunAsync(sb.ToString());
        return response?.ToString() ?? string.Empty;
    }

    // ---------- Helpers ----------

    private static async Task<string> RunWithOllamaAsync(string model, string instructions, string prompt)
    {
        var endpoint = Environment.GetEnvironmentVariable("AGENT_TOOL_OLLAMA_ENDPOINT") ?? "http://localhost:11434";
        using var http = new System.Net.Http.HttpClient { BaseAddress = new Uri(endpoint) };
        static string JsonEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder();
            foreach (var ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 32) sb.AppendFormat("\\u{0:x4}", (int)ch); else sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }
        var json = $"{{\"model\":\"{JsonEscape(model)}\",\"messages\":[{{\"role\":\"system\",\"content\":\"{JsonEscape(instructions)}\"}},{{\"role\":\"user\",\"content\":\"{JsonEscape(prompt)}\"}}]}}";
        using var content = new System.Net.Http.StringContent(json, Encoding.UTF8, "application/json");
        var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, "/api/chat") { Content = content };
        var response = await http.SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var assembled = new StringBuilder();
        while (true)
        {
            var line = await reader.ReadLineAsync();
            if (line == null) break; // end of stream
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("message", out var msgElem) &&
                    msgElem.TryGetProperty("content", out var contentElem) &&
                    contentElem.ValueKind == JsonValueKind.String)
                {
                    var token = contentElem.GetString();
                    if (!string.IsNullOrEmpty(token))
                    {
                        Console.Write(token); // live stream to console
                        assembled.Append(token);
                    }
                }
                if (doc.RootElement.TryGetProperty("done", out var doneElem) && doneElem.ValueKind == JsonValueKind.True)
                {
                    Console.WriteLine(); // newline after completion
                    break;
                }
            }
            catch
            {
                // Ignore malformed lines
            }
        }
        return assembled.ToString();
    }

    private static ChatClient CreateChatClient()
    {
        // Configure Azure OpenAI client from environment variables.
        // Required:
        //   AGENT_TOOL_AOAI_ENDPOINT   (e.g. https://my-resource.openai.azure.com)
        //   AGENT_TOOL_AOAI_DEPLOYMENT (e.g. gpt-4o-mini)
        var endpoint = Environment.GetEnvironmentVariable("AGENT_TOOL_AOAI_ENDPOINT");
        var deployment = Environment.GetEnvironmentVariable("AGENT_TOOL_AOAI_DEPLOYMENT");

        if (string.IsNullOrWhiteSpace(endpoint))
        {
            throw new InvalidOperationException("Environment variable AGENT_TOOL_AOAI_ENDPOINT is not set.");
        }

        if (string.IsNullOrWhiteSpace(deployment))
        {
            throw new InvalidOperationException("Environment variable AGENT_TOOL_AOAI_DEPLOYMENT is not set.");
        }

        var client = new AzureOpenAIClient(new Uri(endpoint), new AzureCliCredential());

        // This returns OpenAI.Chat.ChatClient (namespace OpenAI.Chat).
        return client.GetChatClient(deployment);
    }

    private static string? FindRepoRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            var agentsFile = Path.Combine(dir.FullName, AgentsFileName);
            var agentsDir = Path.Combine(dir.FullName, DefaultAgentsDirName);

            if (File.Exists(agentsFile) || Directory.Exists(agentsDir))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static string? ReadFileIfExists(string path)
        => File.Exists(path) ? File.ReadAllText(path) : null;

    private static (Dictionary<string, string> Meta, string Body) ParseFrontMatter(string text)
    {
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!text.TrimStart().StartsWith("---"))
        {
            return (meta, text);
        }

        var match = Regex.Match(text, @"^---\s*\r?\n(.*?)\r?\n---\s*\r?\n(.*)$", RegexOptions.Singleline);
        if (!match.Success)
        {
            return (meta, text);
        }

        var yaml = match.Groups[1].Value;
        var body = match.Groups[2].Value;

        foreach (var rawLine in yaml.Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
            {
                continue;
            }

            var idx = line.IndexOf(':');
            if (idx <= 0)
            {
                continue;
            }

            var key = line[..idx].Trim();
            var value = line[(idx + 1)..].Trim();

            meta[key] = value;
        }

        return (meta, body);
    }

    private static IReadOnlyList<string> ParseMcpServers(Dictionary<string, string> meta) => ParseList(meta, "mcpServers");

    private static IReadOnlyList<string> ParseList(Dictionary<string,string> meta, string key)
    {
        if (!meta.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();
        value = value.Trim();
        var items = new List<string>();
        string inner = value;
        if (value.StartsWith("[") && value.EndsWith("]")) inner = value[1..^1];
        foreach (var part in inner.Split(','))
        {
            var name = part.Trim().Trim('"','\'');
            if (!string.IsNullOrWhiteSpace(name)) items.Add(name);
        }
        return items;
    }

    private static McpConfig? TryLoadMcpConfig(string root)
    {
        var candidates = new[]
        {
            Path.Combine(root, ".mcp.json"),
            Path.Combine(root, ".vscode", "mcp.json")
        };

        foreach (var path in candidates)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                using var stream = File.OpenRead(path);
                using var doc = JsonDocument.Parse(stream);

                if (!doc.RootElement.TryGetProperty("servers", out var serversElement) ||
                    serversElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var dict = new Dictionary<string, McpServerInfo>(StringComparer.OrdinalIgnoreCase);

                foreach (var serverProp in serversElement.EnumerateObject())
                {
                    var name = serverProp.Name;
                    var elem = serverProp.Value;

                    string? url = elem.TryGetProperty("url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                        ? urlProp.GetString()
                        : null;

                    string? command = elem.TryGetProperty("command", out var cmdProp) && cmdProp.ValueKind == JsonValueKind.String
                        ? cmdProp.GetString()
                        : null;

                    string? transport = elem.TryGetProperty("transport", out var transProp) && transProp.ValueKind == JsonValueKind.String
                        ? transProp.GetString()
                        : null;

                    dict[name] = new McpServerInfo(name, url, command, transport);
                }

                return new McpConfig(dict);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to parse MCP config at {path}: {ex.Message}");
            }
        }

        return null;
    }

    private static string? ParseOptionValue(IEnumerable<string> args, string optionName)
    {
        var array = args.ToArray();
        for (var i = 0; i < array.Length; i++)
        {
            var arg = array[i];

            if (string.Equals(arg, optionName, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < array.Length)
                {
                    return array[i + 1];
                }

                return null;
            }

            if (arg.StartsWith(optionName + "=", StringComparison.OrdinalIgnoreCase))
            {
                return arg.Substring(optionName.Length + 1);
            }
        }

        return null;
    }

    private static void PrintPreview(string text, int lineLimit)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length && i < lineLimit; i++)
        {
            Console.WriteLine(lines[i]);
        }

        if (lines.Length > lineLimit)
        {
            Console.WriteLine("... (truncated)");
        }
    }

    private static string Slugify(string value)
    {
        value = value.Trim().ToLowerInvariant();
        value = Regex.Replace(value, @"\s+", "-");
        value = Regex.Replace(value, @"[^a-z0-9\-]", "");
        value = Regex.Replace(value, @"-+", "-");
        return string.IsNullOrWhiteSpace(value) ? "agent" : value;
    }

    private static async Task RunInteractiveAsync(
        string root,
        string? globalAgentsMd,
        string? globalPlansMd,
        McpConfig? mcpConfig)
    {
        Console.WriteLine("Interactive agent session. Type 'help' for commands, 'exit' to quit.");
        Console.WriteLine();
        await ListAgentsAsync(root, globalAgentsMd, globalPlansMd, mcpConfig);

        while (true)
        {
            Console.Write("agents> ");
            var line = Console.ReadLine();
            if (line is null)
            {
                break;
            }
            line = line.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            if (line.Equals("exit", StringComparison.OrdinalIgnoreCase) || line.Equals("quit", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            if (line.Equals("help", StringComparison.OrdinalIgnoreCase) || line.Equals("?", StringComparison.OrdinalIgnoreCase))
            {
                PrintUsage(root);
                continue;
            }

            var parts = SplitArgs(line);
            if (parts.Length == 0)
            {
                continue;
            }
            var cmd = parts[0].ToLowerInvariant();
            var rest = parts.Skip(1).ToArray();
            switch (cmd)
            {
                case "list":
                    await ListAgentsAsync(root, globalAgentsMd, globalPlansMd, mcpConfig);
                    break;
                case "run":
                    await RunAgentCommandAsync(root, globalAgentsMd, globalPlansMd, mcpConfig, rest);
                    break;
                case "delegate":
                    await DelegateAgentCommandAsync(root, rest, globalAgentsMd, globalPlansMd, mcpConfig);
                    break;
                case "new-agent":
                    await NewAgentCommandAsync(root, globalAgentsMd, globalPlansMd, rest);
                    break;
                case "new-plan":
                    await NewPlanCommandAsync(root, rest);
                    break;
                default:
                    Console.WriteLine($"Unknown command '{cmd}'. Type 'help' for usage.");
                    break;
            }
        }
    }

    private static async Task DelegateAgentCommandAsync(string root, string[] args, string? globalAgentsMd, string? globalPlansMd, McpConfig? mcpConfig)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: delegate <source-agent> <target-agent> --prompt \"...\"");
            return;
        }
        var source = args[0];
        var target = args[1];
        var prompt = ParseOptionValue(args.Skip(2), "--prompt") ?? string.Join(" ", args.Skip(2));
        var agents = DiscoverAgents(root);
        var sourceDef = agents.FirstOrDefault(a => a.Name.Equals(source, StringComparison.OrdinalIgnoreCase));
        var targetDef = agents.FirstOrDefault(a => a.Name.Equals(target, StringComparison.OrdinalIgnoreCase));
        if (sourceDef is null || targetDef is null)
        {
            Console.Error.WriteLine("Source or target agent not found.");
            return;
        }
        if (!sourceDef.CallableAgents.Contains(targetDef.Name, StringComparer.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"Agent '{source}' is not allowed to call '{target}'.");
            return;
        }
        Console.WriteLine($"Delegating from '{source}' to '{target}'...");
        await RunAgentDirectAsync(targetDef, prompt, globalAgentsMd, globalPlansMd, mcpConfig);
    }

    private static async Task RunAgentDirectAsync(AgentDefinition agentDef, string prompt, string? globalAgentsMd, string? globalPlansMd, McpConfig? mcpConfig)
    {
        var instructions = BuildInstructions(agentDef, globalAgentsMd, globalPlansMd, mcpConfig);
        var modelRaw = agentDef.Model;
        if (!string.IsNullOrWhiteSpace(modelRaw) && modelRaw.Contains('@') && modelRaw.EndsWith("@ollama", StringComparison.OrdinalIgnoreCase))
        {
            var providerModel = modelRaw.Split('@')[0];
            var ollamaResponse = await RunWithOllamaAsync(providerModel, instructions, prompt);
            Console.WriteLine(ollamaResponse);
            return;
        }
        var chatClient = CreateChatClient();
        var agent = chatClient.CreateAIAgent(instructions: instructions, name: agentDef.Name);
        var response = await agent.RunAsync(prompt);
        Console.WriteLine(response?.ToString());
    }

    private static string[] SplitArgs(string input)
    {
        var pattern = @"(?:""([^""]*)"")|(\S+)";
        var matches = Regex.Matches(input, pattern);
        var list = new List<string>();
        foreach (Match m in matches)
        {
            if (m.Groups[1].Success)
            {
                list.Add(m.Groups[1].Value);
            }
            else if (m.Groups[2].Success)
            {
                list.Add(m.Groups[2].Value);
            }
        }
        return list.ToArray();
    }
}
