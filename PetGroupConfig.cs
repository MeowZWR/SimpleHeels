using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Lumina.Extensions;
using Newtonsoft.Json;
using ObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;
using LuminaCompanion = Lumina.Excel.Sheets.Companion;

namespace SimpleHeels;

public enum PetAssignmentKind : byte {
    Companion = 0,
    Summon = 1,
}

public class PetAssignment {
    public string Name = string.Empty;
    public PetAssignmentKind Kind;
    public float BaseOffset;
}

public class PetGroupConfig {
    public bool Enabled = true;
    public bool ApplyEquipmentOffsetToAll;
    public List<PetAssignment> Assignments = new();

    private static string FilePath => Path.Join(PluginService.PluginInterface.ConfigDirectory.FullName, "PetGroup.json");

    public static PetGroupConfig Load() {
        try {
            if (File.Exists(FilePath)) {
                var loaded = JsonConvert.DeserializeObject<PetGroupConfig>(File.ReadAllText(FilePath, Encoding.UTF8));
                if (loaded != null) {
                    loaded.Assignments ??= new List<PetAssignment>();
                    return loaded;
                }
            }
        } catch (Exception ex) {
            PluginService.Log.Warning(ex, "Failed to load PetGroup.json");
        }

        return new PetGroupConfig();
    }

    public void Save() {
        var dir = PluginService.PluginInterface.ConfigDirectory;
        if (!dir.Exists) dir.Create();
        File.WriteAllText(FilePath, JsonConvert.SerializeObject(this, Formatting.Indented), new UTF8Encoding(false));
    }

    public unsafe bool TryGetOffset(GameObject* obj, out IOffsetProvider? provider) {
        provider = null;
        if (!Enabled || obj == null) return false;
        if (!TryGetKind(obj, out var kind) || !IsHumanModel(obj)) return false;

        var assignment = FindAssignment(obj, kind);
        if (assignment == null && !ApplyEquipmentOffsetToAll) return false;

        var equipment = Plugin.GetEquipmentOffset((Human*)obj->DrawObject);
        provider = new ModelOffsetProvider((assignment?.BaseOffset ?? 0f) + equipment);
        return true;
    }

    private unsafe PetAssignment? FindAssignment(GameObject* obj, PetAssignmentKind kind) {
        if (Assignments.Count == 0) return null;
        var objectName = SeString.Parse(obj->Name).TextValue;
        var byObjectName = Assignments.FirstOrDefault(a => a.Kind == kind && NamesEqual(a.Name, objectName));
        if (byObjectName != null) return byObjectName;
        if (kind != PetAssignmentKind.Companion) return null;

        var species = CompanionSpeciesName(obj->BaseId);
        if (species == null) return null;
        return Assignments.FirstOrDefault(a => a.Kind == PetAssignmentKind.Companion && NamesEqual(a.Name, species));
    }

    private static bool NamesEqual(string? left, string? right) {
        return !string.IsNullOrWhiteSpace(left) && left.Equals(right, StringComparison.OrdinalIgnoreCase);
    }

    private static string? CompanionSpeciesName(uint baseId) {
        var row = PluginService.Data.GetExcelSheet<LuminaCompanion>()?.GetRow(baseId);
        if (row == null) return null;
        var name = row.Value.Singular.ExtractText();
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    public static unsafe bool TryGetKind(GameObject* obj, out PetAssignmentKind kind) {
        switch (obj->ObjectKind) {
            case ObjectKind.Companion:
                kind = PetAssignmentKind.Companion;
                return true;
            case ObjectKind.BattleNpc when obj->OwnerId != 0 && obj->OwnerId != Constants.InvalidObjectId:
                kind = PetAssignmentKind.Summon;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    public static unsafe bool IsHumanModel(GameObject* obj) {
        if (obj == null || obj->DrawObject == null) return false;
        if (obj->DrawObject->Object.GetObjectType() != ObjectType.CharacterBase) return false;
        return ((CharacterBase*)obj->DrawObject)->GetModelType() == CharacterBase.ModelType.Human;
    }
}
