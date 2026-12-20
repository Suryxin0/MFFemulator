namespace MFFemulator.Game.Characters;

public abstract record SpecialEquipmentAction;
public sealed record EquipSpecialGear(long Serial, int Hero, int Slot) : SpecialEquipmentAction;
public sealed record UnequipSpecialGear(int Hero, int Slot) : SpecialEquipmentAction;
public sealed record OpenSpecialGearSlot(int Hero) : SpecialEquipmentAction;
public sealed record SaveSpecialGearContents(int Hero, IReadOnlyDictionary<int, int[]> Contents) : SpecialEquipmentAction;
public sealed record LockSpecialGear(long Serial, bool Locked) : SpecialEquipmentAction;
public sealed record SellSpecialGear(IReadOnlyDictionary<long, long> Amounts) : SpecialEquipmentAction;
public sealed record ConvertSpecialGear(IReadOnlyList<long> Serials) : SpecialEquipmentAction;
public sealed record SpecialGearTarget(long Serial, int Hero, int Slot);
public sealed record EnhanceSpecialGear(SpecialGearTarget Target, IReadOnlyDictionary<long, long> Materials) : SpecialEquipmentAction;
public sealed record RerollSpecialGear(SpecialGearTarget Target, long Material) : SpecialEquipmentAction;
public sealed record AwakenSpecialGear(SpecialGearTarget Target, bool Repeat, IReadOnlyList<long> Materials) : SpecialEquipmentAction;
public sealed record ExchangeSpecialGear(SpecialGearTarget Target, int TicketType, long Ticket, int Result) : SpecialEquipmentAction;
