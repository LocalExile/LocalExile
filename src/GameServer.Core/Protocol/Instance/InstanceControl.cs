using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// Localhost control channel from GameServer.Gateway to GameServer.Auth (one JSON object per line, one request per TCP
/// connection). Auth owns the login connections and the <see cref="World.InstanceRegistry"/>; the Gateway asks it which
/// area/instance a ticket belongs to, for instance lists, and to move a player (Auth issues the new ticket; the Gateway
/// sends it to the client in 0x27).
/// Port: localexile.conf AuthControl.Port or Game_AUTH_CONTROL_PORT (default 20495), bound to 127.0.0.1 only.
/// </summary>
public static class InstanceControl
{
    public const int DefaultPort = 20495;

    public static int Port => ServerConfig.ControlPort;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Sends one request to Auth and returns its answer (Ok = false with Error on any failure).</summary>
    public static async Task<ControlResponse> CallAsync(ControlRequest request, int? port = null, CancellationToken ct = default)
    {
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", port ?? Port, ct);
            using var stream = tcp.GetStream();
            byte[] line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, Json) + "\n");
            await stream.WriteAsync(line, ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? reply = await reader.ReadLineAsync(ct);
            return reply is null
                ? new ControlResponse { Ok = false, Error = "no reply" }
                : JsonSerializer.Deserialize<ControlResponse>(reply, Json) ?? new ControlResponse { Ok = false, Error = "bad reply" };
        }
        catch (Exception ex) when (ex is IOException or SocketException or JsonException)
        {
            return new ControlResponse { Ok = false, Error = ex.Message };
        }
    }
}

/// <summary>
/// Ops: "resolve" (Ticket) → the ticket's area, seed, instance, character; "list" (Ticket, Area) → live instances of
/// Area; "exists" (Ticket, Area, Instance) → whether Instance is live in the caller's league (matching Area when
/// non-zero, respecting SSF ownership); "transfer" (Ticket, Area, Instance = 0 for the default choice, New = true for a
/// fresh instance) → Auth moves
/// the ticket's player and returns the destination's new Ticket (with New, Seed ≠ 0 gives the new instance that seed:
/// the Gateway's capture tour; HoldsSource makes the new instance hold the ticket's instance, which then does not expire
/// before it, and the response's Holds names the held instance, 0 when none was held); "leave" (Ticket) → the player left its instance (expiry starts);
/// "set_level" (Ticket, Level) → the ticket's character gets that level (1 to 100) in the account store;
/// "set_portrait" (Ticket, Portrait) → the ticket's character's worn portrait, which the character list shows;
/// "set_portrait_frame" (Ticket, PortraitFrame) → the same for its frame, which the game takes at the next login;
/// "gateway_attach" → keeps a persistent reverse NDJSON stream open from Gateway to Auth so Auth can dispatch
/// "character_created" (Account, CharacterId, Character, Class, League, Hardcore, Ssf, LeagueForm, CreationOptions)
/// before sending S→C 0x15 / 0x13 and receive StartingAreaId / StartingLevel / SuppressStartKit overrides.
/// </summary>
public sealed record ControlRequest
{
    public string Op { get; init; } = "";
    public uint Ticket { get; init; }
    public ushort Area { get; init; }
    public ulong Instance { get; init; }
    public bool New { get; init; }
    /// <summary>When creating a map instance, limit it to one character at a time.</summary>
    public bool SinglePlayer { get; init; }
    public uint Seed { get; init; }
    public int Level { get; init; }
    public ushort Portrait { get; init; }
    public ushort PortraitFrame { get; init; }
    public string? Owner { get; init; }
    public string? Account { get; init; }
    public Guid? CharacterId { get; init; }
    public string? Character { get; init; }
    public int Class { get; init; }
    public string? League { get; init; }
    public bool Hardcore { get; init; }
    public bool Ssf { get; init; }
    public string? LeagueForm { get; init; }
    public Dictionary<string, string>? CreationOptions { get; init; }
    /// <summary>The requester's party (character names), for the instance chooser: an instance is listed only to the
    /// character that made it, its occupants, and their party.</summary>
    public List<string>? Party { get; init; }
    /// <summary>For "transfer" with a specific <see cref="Instance"/>: enforce chooser visibility privacy
    /// (creator/owner, occupant, or party membership) before entering.</summary>
    public bool CheckVisibility { get; init; }
    /// <summary>For "transfer" with <see cref="New"/>: the new instance holds the ticket's instance (see
    /// <c>AreaInstanceState.Holds</c>).</summary>
    public bool HoldsSource { get; init; }
}

public sealed record ControlResponse
{
    public const string SinglePlayerInstanceFull = "This area allows only one player at a time.";

    public bool Ok { get; init; }
    public string? Error { get; init; }
    /// <summary>"exists": whether the queried instance is live and enterable in the caller's league.</summary>
    public bool? Exists { get; init; }
    public ushort Area { get; init; }
    public uint Seed { get; init; }
    public ulong Instance { get; init; }
    /// <summary>"resolve" and "transfer": when Auth created the instance (Unix ms). With <see cref="Instance"/> it
    /// names the instance across Auth restarts, which start the ids at 1 again.</summary>
    public long Created { get; init; }
    public string? InstanceOwner { get; init; }
    public uint Ticket { get; init; }
    public bool IsTown { get; init; }
    /// <summary>"transfer": the instance the new one holds (<see cref="ControlRequest.HoldsSource"/>), 0 when none.</summary>
    public ulong Holds { get; init; }
    public string? Character { get; init; }
    /// <summary>Stable account-character identity; reused display names must not reactivate old tickets/world state.</summary>
    public Guid? CharacterId { get; init; }
    /// <summary>"resolve": the name of the account the character belongs to (its stash is the account's).</summary>
    public string? Account { get; init; }
    /// <summary>The canonical full league name; selected modes are explicit flags, not inferred from this display name.</summary>
    public string? League { get; init; }
    public bool Hardcore { get; init; }
    public bool Ssf { get; init; }
    /// <summary>The league form (<see cref="GameServer.Core.Accounts.League.Form"/>): the module the character plays by.</summary>
    public string? LeagueForm { get; init; }
    /// <summary>The character's class: Characters.dat IntegerId (CharacterClass), the Witch (3) if unknown.</summary>
    public int Class { get; init; } = 3;
    /// <summary>The character's level (from the account store).</summary>
    public int Level { get; init; } = 1;
    /// <summary>"resolve": the portrait frame the character logged in with (a later pick waits for the next login).</summary>
    public ushort PortraitFrame { get; init; }
    /// <summary>"resolve": the character's last town (HASH16): Resurrect in Town goes there. 0 before it has entered a
    /// town (the death screen then has no Resurrect in Town). An Auth that does not send it leaves Lioneye's Watch.</summary>
    public ushort LastTown { get; init; } = 0x235c;
    public List<ControlInstance>? Instances { get; init; }
    /// <summary>"character_created": optional town WorldAreas Id to set as LastTown before first AssignStart.</summary>
    public string? StartingAreaId { get; init; }
    /// <summary>"character_created": optional starting level (1..100) to commit before S→C 0x15 / 0x13.</summary>
    public int? StartingLevel { get; init; }
    /// <summary>"character_created": whether Gateway pre-seeded an empty save to suppress StartKit/Tutorial.</summary>
    public bool SuppressStartKit { get; init; }
}

public sealed record ControlInstance(ulong Id, long CreatedUnix, int SecondsLeft, List<string> Players);
