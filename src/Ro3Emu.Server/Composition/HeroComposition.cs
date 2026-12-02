using Ro3Emu.Server.Accounts;
using Ro3Emu.Server.Data;
using Ro3Emu.Server.Game;

namespace Ro3Emu.Server;

/// <summary>
/// Hero Saga's own GM commands that reach other services: !enviar (system mail to any character, also offline) and
/// !step (a scripted scene jumps to a step). The rest of Hero Saga's commands live in GmCommands and the services that
/// register them (FakePlayerService: !fakeplayer, GvgSimService: !gvg).
/// </summary>
internal static class HeroComposition
{
    public static void RegisterHeroGm(WebApplication app)
    {
        var gm = app.Services.GetRequiredService<GmCommands>();
        var data = app.Services.GetRequiredService<GameData>();
        var roles = app.Services.GetRequiredService<RoleStore>();
        var mail = app.Services.GetRequiredService<MailService>();
        var dungeons = app.Services.GetRequiredService<DungeonService>();

        gm.Register("step", "<n> (test aid: the scripted scene you are in goes to its step n)", async (s, a) =>
        {
            if (a.Length != 1 || !int.TryParse(a[0], out int step)) throw new ArgumentException("<n>");
            await GmCommands.ReplyAsync(s, await dungeons.Scripted.JumpToStepAsync(s, step));
        });

        // "!enviar Fulano 3 500" gives another character an item (3 = cash, 1 = Zeny) as a system mail attachment, so it
        // reaches a role that is offline and is stored by the mail's own transaction. Every GM line is already logged
        // with the GM's name ("GM {Name}: {Line}").
        gm.Register("enviar", "<personagem> <id|nome do item> [quantidade] (correio do sistema, também offline; 3 = cash)", async (s, args) =>
        {
            if (args.Length < 2) throw new ArgumentException("<personagem> <id|nome do item> [quantidade]");
            if (roles.FindByName(args[0]) is not { } role)
            {
                await GmCommands.ReplyAsync(s, $"Personagem '{args[0]}' não encontrado.");
                return;
            }
            var rest = args[1..];
            bool counted = rest.Length > 1 && int.TryParse(rest[^1], out _);
            int count = counted ? GmCommands.I(rest[^1]) : 1;
            string itemText = string.Join(' ', counted ? rest[..^1] : rest);
            long entry = long.TryParse(itemText, out long id) ? id : data.FindItems(itemText).FirstOrDefault().Id;
            if (entry is <= 0 or > int.MaxValue || Data.Config.ItemConfig.Get(data, entry) is null)
            {
                await GmCommands.ReplyAsync(s, $"Item '{itemText}' não encontrado.");
                return;
            }
            if (count <= 0)
            {
                await GmCommands.ReplyAsync(s, "A quantidade precisa ser maior que zero.");
                return;
            }
            string itemName = data.ItemName(entry) is { Length: > 0 } named ? named : $"item {entry}";
            string mailId = await mail.SendRawAsync(role.Id, "Hero Saga",
                $"Enviado pela equipe Hero Saga: {count}x {itemName}.", [new MailService.Attachment((int)entry, count)], sender: "Hero Saga");
            await GmCommands.ReplyAsync(s, $"Enviado {count}x {itemName} para {role.Name} pelo correio ({mailId}).");
        });
    }
}
