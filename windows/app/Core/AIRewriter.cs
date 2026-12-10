using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Murmur;

/// API keys live in Windows Credential Manager (generic credentials "Murmur/ai/<provider>"), never in settings files.
public static class CredentialStore
{
    const int CRED_TYPE_GENERIC = 1;
    const int CRED_PERSIST_LOCAL_MACHINE = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredReadW(string target, int type, int flags, out IntPtr credential);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWriteW(ref CREDENTIAL credential, int flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDeleteW(string target, int type, int flags);
    [DllImport("advapi32.dll")]
    static extern void CredFree(IntPtr buffer);

    static string Target(string account) => "Murmur/ai/" + account;

    public static string? Get(string account)
    {
        if (!CredReadW(Target(account), CRED_TYPE_GENERIC, 0, out var p)) return null;
        try
        {
            var c = Marshal.PtrToStructure<CREDENTIAL>(p);
            if (c.CredentialBlobSize == 0) return null;
            var bytes = new byte[c.CredentialBlobSize];
            Marshal.Copy(c.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally { CredFree(p); }
    }

    public static void Set(string account, string? value)
    {
        CredDeleteW(Target(account), CRED_TYPE_GENERIC, 0);
        if (string.IsNullOrEmpty(value)) return;
        var bytes = Encoding.UTF8.GetBytes(value);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var c = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC, TargetName = Target(account), CredentialBlobSize = bytes.Length,
                CredentialBlob = blob, Persist = CRED_PERSIST_LOCAL_MACHINE, UserName = "Murmur",
            };
            if (!CredWriteW(ref c, 0)) Log.Write($"credential write failed: {Marshal.GetLastWin32Error()}");
        }
        finally { Marshal.FreeHGlobal(blob); }
    }
}

public sealed class RewriteException : Exception
{
    public RewriteException(string m) : base(m) { }
}

/// Optional cloud rewrite for the Prompt style: turns rambling dictation into an engineered prompt.
/// Off unless the user adds their own key.
public sealed class AIRewriter
{
    public static readonly AIRewriter Shared = new();
    readonly Dictionary<AIProvider, bool> _hasKey = new();
    public event Action? KeysChanged;

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    AIRewriter() => RefreshKeys();

    public string? Key(AIProvider p) => CredentialStore.Get(p.ToString().ToLowerInvariant());

    public void SetKey(AIProvider p, string? v)
    {
        CredentialStore.Set(p.ToString().ToLowerInvariant(), v?.Trim());
        RefreshKeys();
    }

    void RefreshKeys()
    {
        foreach (AIProvider p in Enum.GetValues(typeof(AIProvider))) _hasKey[p] = !string.IsNullOrEmpty(Key(p));
        KeysChanged?.Invoke();
    }

    public bool HasKey(AIProvider p) => _hasKey.GetValueOrDefault(p);
    public bool IsReady => HasKey(Prefs.Shared.AiProvider);

    public const string DefaultInstructions =
        "You are an expert prompt engineer. The user dictated a request to an AI coding agent by voice. Rewrite it into the prompt they meant to write.\n\n" +
        "Rules:\n" +
        "- Keep every requirement, constraint, name, file, number and detail they said. Never invent facts, features or context.\n" +
        "- Remove filler, repetition and false starts. Keep their intent and their voice.\n" +
        "- Structure it: a one-line goal, then the relevant context, then the requirements as short bullets, then constraints, then what \"done\" means and how to verify it.\n" +
        "- Write directly to the agent, in the imperative.\n" +
        "- If the dictation is a short reply, an answer, or a quick question rather than a task, return it cleaned up but not expanded.\n" +
        "- Output only the prompt: no preamble, no quotes, no code fences around it.";

    /// Rewrites `text`. Throws on any failure; the caller falls back to the plain transcription.
    public async Task<string> Rewrite(string text)
    {
        var prefs = Prefs.Shared;
        var provider = prefs.AiProvider;
        var key = Key(provider);
        if (string.IsNullOrEmpty(key)) throw new RewriteException("No API key");
        var system = string.IsNullOrWhiteSpace(prefs.PromptInstructions) ? DefaultInstructions : prefs.PromptInstructions;
        var rules = prefs.PromptRules.Trim();
        if (rules.Length > 0) system += "\n\nAlways fold these standing instructions into the prompt:\n" + rules;
        return provider == AIProvider.Gemini
            ? await Gemini(text, system, key, prefs.GeminiModel)
            : await Claude(text, system, key, prefs.ClaudeModel);
    }

    static string ErrorMessage(JsonNode? json, string fallback) =>
        json?["error"]?["message"]?.GetValue<string>() ?? fallback;

    async Task<string> Gemini(string text, string system, string key, string model, bool thinkingOff = true)
    {
        var gen = new JsonObject { ["maxOutputTokens"] = 4096 };
        if (thinkingOff) gen["thinkingConfig"] = new JsonObject { ["thinkingBudget"] = 0 };  // speed: no hidden reasoning pass
        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = system }) },
            ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = new JsonArray(new JsonObject { ["text"] = text }) }),
            ["generationConfig"] = gen,
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent")
        { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Add("x-goog-api-key", key);
        using var resp = await Http.SendAsync(req);
        var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
        var code = (int)resp.StatusCode;
        if (code == 400 && thinkingOff) return await Gemini(text, system, key, model, false);  // a model that can't turn thinking off
        if (code != 200) throw new RewriteException($"{code}: {ErrorMessage(json, "request failed")}");
        var parts = json?["candidates"]?[0]?["content"]?["parts"]?.AsArray();
        var out_ = string.Concat(parts?.Select(p => p?["text"]?.GetValue<string>() ?? "") ?? Array.Empty<string>()).Trim();
        if (out_.Length == 0) throw new RewriteException("Empty reply");
        return out_;
    }

    /// Lists the models this key can use and picks the newest general "flash" model (fast, cheap).
    public async Task<string> DetectGeminiModel(string key)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/models?pageSize=200");
        req.Headers.Add("x-goog-api-key", key);
        using var resp = await Http.SendAsync(req);
        var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
        if ((int)resp.StatusCode != 200) throw new RewriteException($"{(int)resp.StatusCode}: {ErrorMessage(json, "key rejected")}");
        var names = new List<string>();
        foreach (var m in json?["models"]?.AsArray() ?? new JsonArray())
        {
            var n = m?["name"]?.GetValue<string>();
            var methods = m?["supportedGenerationMethods"]?.AsArray().Select(x => x?.GetValue<string>()).ToList();
            if (n != null && methods != null && methods.Contains("generateContent")) names.Add(n.Replace("models/", ""));
        }
        var skip = new[] { "lite", "image", "tts", "audio", "live", "embedding", "exp", "preview", "thinking", "8b", "vision" };
        var flash = names.Where(n => n.StartsWith("gemini-") && n.Contains("flash") && !skip.Any(n.Contains)).ToList();
        static double Version(string n) => double.TryParse(n.Split('-').Skip(1).FirstOrDefault(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
        var best = flash.OrderByDescending(Version).ThenBy(n => n.Length).FirstOrDefault();
        return best ?? names.FirstOrDefault(n => n.Contains("flash")) ?? names.FirstOrDefault() ?? throw new RewriteException("No models");
    }

    async Task<string> Claude(string text, string system, string key, string model)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = 4096,
            ["system"] = system,
            ["output_config"] = new JsonObject { ["effort"] = "low" },  // a rewrite needs little reasoning; keeps it quick
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = text }),
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages")
        { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Add("x-api-key", key);
        req.Headers.Add("anthropic-version", "2023-06-01");
        using var resp = await Http.SendAsync(req);
        var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
        if ((int)resp.StatusCode != 200) throw new RewriteException($"{(int)resp.StatusCode}: {ErrorMessage(json, "request failed")}");
        if (json?["stop_reason"]?.GetValue<string>() == "refusal") throw new RewriteException("The model declined");
        var out_ = string.Concat((json?["content"]?.AsArray() ?? new JsonArray())
            .Where(b => b?["type"]?.GetValue<string>() == "text").Select(b => b?["text"]?.GetValue<string>() ?? "")).Trim();
        if (out_.Length == 0) throw new RewriteException("Empty reply");
        return out_;
    }

    /// Checks a Claude key with a free metadata call.
    public async Task TestClaude(string key)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/v1/models");
        req.Headers.Add("x-api-key", key);
        req.Headers.Add("anthropic-version", "2023-06-01");
        using var resp = await Http.SendAsync(req);
        if ((int)resp.StatusCode != 200)
        {
            JsonNode? json = null;
            try { json = JsonNode.Parse(await resp.Content.ReadAsStringAsync()); } catch { }
            throw new RewriteException($"{(int)resp.StatusCode}: {ErrorMessage(json, "key rejected")}");
        }
    }
}
