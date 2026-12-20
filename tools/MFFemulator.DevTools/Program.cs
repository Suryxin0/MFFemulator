using System.Text.Json;
using MFFemulator.DevTools;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: DevTools (create | create-hero-closure | create-uniform | create-uru | create-artifact | create-special-equipment | create-comic-card | create-account-progression | create-mailbox-agent | create-squad-crafting | create-shop | create-challenge) <new-directory> <content-directory> | inspect <directory> | restore <directory>");
    return 2;
}
try
{
    object result = args[0] switch
    {
        "create" when args.Length == 3 => await DevelopmentScenarios.CreateAsync(args[1], args[2]),
        "create-hero-closure" when args.Length == 3 => await DevelopmentScenarios.CreateAsync(args[1], args[2], heroClosure: true),
        "create-uniform" when args.Length == 3 => await DevelopmentScenarios.CreateAsync(args[1], args[2], uniforms: true),
        "create-uru" when args.Length == 3 => await DevelopmentScenarios.CreateAsync(args[1], args[2], uru: true),
        "create-artifact" when args.Length == 3 => await DevelopmentScenarios.CreateAsync(args[1], args[2], artifact: true),
        "create-special-equipment" when args.Length == 3 => await DevelopmentScenarios.CreateAsync(args[1], args[2], specialEquipment: true),
        "create-comic-card" when args.Length == 3 => await DevelopmentScenarios.CreateAsync(args[1], args[2], comicCards: true),
        "create-account-progression" when args.Length == 3 => await DevelopmentScenarios.CreateAsync(args[1], args[2], accountProgression: true),
        "create-mailbox-agent" when args.Length == 3 => await DevelopmentScenarios.CreateAsync(args[1], args[2], mailboxAgent: true),
        "create-squad-crafting" when args.Length == 3 => await DevelopmentScenarios.CreateAsync(args[1], args[2], squadCrafting: true),
        "create-shop" when args.Length == 3 => await DevelopmentScenarios.CreateAsync(args[1], args[2], shop: true),
        "create-challenge" when args.Length == 3 => await DevelopmentScenarios.CreateAsync(args[1], args[2], challenge: true),
        "inspect" when args.Length == 2 => await DevelopmentScenarios.InspectAsync(args[1]),
        "restore" when args.Length == 2 => await DevelopmentScenarios.RestoreAsync(args[1]),
        _ => throw new ArgumentException("Unknown development-tool command.")
    };
    Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerOptions.Web) { WriteIndented = true }));
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
