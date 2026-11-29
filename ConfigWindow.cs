using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using Lumina.Extensions;
using Newtonsoft.Json;
using SimpleHeels.Files;
using SimpleHeels.Utility;
using ObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;
using World = Lumina.Excel.Sheets.World;
using WorldDCGroupType = Lumina.Excel.Sheets.WorldDCGroupType;

namespace SimpleHeels;

public class ConfigWindow : Window {
    private static FileDialogManager? _fileDialogManager;
    private readonly PluginConfig config;
    private readonly Stopwatch hiddenStopwatch = Stopwatch.StartNew();
    
    private readonly Plugin plugin;

    private readonly Lazy<Dictionary<(ushort, ModelSlot), ShoeModel>> shoeModelList = new(() => {
        var dict = new Dictionary<(ushort, ModelSlot), ShoeModel> { [(0, ModelSlot.Feet)] = new() { Id = 0, Name = "Smallclothes (Barefoot)" } };

        foreach (var item in PluginService.Data.GetExcelSheet<Item>().Where(i => i.EquipSlotCategory.Value.Feet != 0)) {
            if (item.ItemUICategory.RowId is not (35 or 36 or 38)) continue;

            var modelBytes = BitConverter.GetBytes(item.ModelMain);
            var modelId = BitConverter.ToUInt16(modelBytes, 0);

            var slot = item.ItemUICategory.RowId switch {
                35 => ModelSlot.Top,
                36 => ModelSlot.Legs,
                _ => ModelSlot.Feet
            };

            if (!dict.ContainsKey((modelId, slot))) dict.Add((modelId, slot), new ShoeModel { Id = modelId, Slot = slot });

            dict[(modelId, slot)].Items.Add(item);
            dict[(modelId, slot)].Name = null;
        }

        return dict;
    });

    private int beginDrag = -1;
    private float checkboxSize = 36;
    private DalamudLinkPayload clickAllowInCutscenePayload;

    private DalamudLinkPayload clickAllowInGposePayload;
    private int endDrag = -1;
    private Vector2 endDragPosition = new();

    private Vector2 firstCheckboxScreenPosition = new(0);

    private string footwearSearch = string.Empty;

    private string groupNameMatchingNewInput = string.Empty;
    private string groupNameMatchingWorldSearch = string.Empty;

    private Vector2 iconButtonSize = new(16);

    private float kofiButtonOffset = 0f;
    private MdlFile? loadedFile;
    private string loadedFilePath = string.Empty;
    private Exception? mdlEditorException;
    private float mdlEditorOffset = 0f;

    private string newName = string.Empty;
    private uint newWorld = 0;

    private CancellationTokenSource? notVisibleWarningCancellationTokenSource;
    private string? PenumbraModFolder;

    private string searchInput = string.Empty;

    private CharacterConfig? selectedCharacter;

    private GroupConfig? selectedGroup;
    private bool petGroupSelected;
    private string petPickerSearch = string.Empty;
    private List<string>? companionNameCatalog;
    private List<string>? summonNameCatalog;
    private string selectedName = string.Empty;
    private uint selectedWorld;
    private bool useTextoolSafeAttribute = true;

    public ConfigWindow(string name, Plugin plugin, PluginConfig config) : base(name, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse) {
        this.config = config;
        this.plugin = plugin;

        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(800, 400), MaximumSize = new Vector2(float.MaxValue) };

        Size = new Vector2(1000, 500);
        SizeCondition = ImGuiCond.FirstUseEver;

        clickAllowInGposePayload = PluginService.ChatGui.AddChatLinkHandler(1000, (_, _) => {
            config.ConfigInGpose = true;
            PluginService.PluginInterface.UiBuilder.DisableGposeUiHide = true;
            IsOpen = true;
        });

        clickAllowInCutscenePayload = PluginService.ChatGui.AddChatLinkHandler(1001, (_, _) => {
            config.ConfigInCutscene = true;
            PluginService.PluginInterface.UiBuilder.DisableCutsceneUiHide = true;
            IsOpen = true;
        });
    }

    public override void OnOpen() {
        UpdatePenumbraModFolder();
    }

    private void UpdatePenumbraModFolder() {
        try {
            var getModDir = PluginService.PluginInterface.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
            PenumbraModFolder = getModDir.InvokeFunc();
            PenumbraModFolder = PenumbraModFolder.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar).Trim(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            PluginService.Log.Debug($"Penumbra文件：{PenumbraModFolder}");
        } catch {
            PenumbraModFolder = null;
        }
    }

    public unsafe void DrawCharacterList() {
        
        var highlightName = PluginService.Objects.LocalPlayer?.Name.TextValue ?? string.Empty;
        var highlightWorld = PluginService.Objects.LocalPlayer?.HomeWorld.RowId ?? 0;

        if (config.IdentifyAs.TryGetValue(PluginService.PlayerState.ContentId, out var identity)) {
            highlightName = identity.Item1;
            highlightWorld = identity.Item2;
            var worldName = PluginService.Data.GetExcelSheet<World>().GetRowOrDefault(identity.Item2)?.Name.ExtractText() ?? $"UnknownWorld#{identity.Item2}";
            ImGui.Text("Current Identity:");
            ImGui.SameLine();
            if (ImGui.SmallButton("Reset")) {
                config.IdentifyAs.Remove(PluginService.PlayerState.ContentId);
            } else {
                ImGui.Text($"\t{identity.Item1}\n\t\t@ {worldName}");
                        
            }
            ImGui.Separator();
            
        }
        
        foreach (var (worldId, characters) in config.WorldCharacterDictionary.ToArray()) {
            var world = PluginService.Data.GetExcelSheet<World>()?.GetRowOrDefault(worldId);
            if (world == null) continue;

            ImGui.TextDisabled($"{world.Value.Name.ExtractText()}");
            ImGuiExt.Separator();
            
            foreach (var (name, characterConfig) in characters.ToArray()) {
                var id = $"{name}##{world.Value.Name.ExtractText()}";
                using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.ParsedGrey, characterConfig.Enabled == false)) {
                    if (ImGui.Selectable(id, selectedCharacter == characterConfig)) {
                        selectedCharacter = characterConfig;
                        selectedName = name;
                        selectedWorld = world.Value.RowId;
                        newName = name;
                        newWorld = world.Value.RowId;
                        selectedGroup = null;
                        petGroupSelected = false;
                    }
                }

                if (highlightName.Equals(name) && highlightWorld == worldId) {
                    using (PluginService.PluginInterface.UiBuilder.IconFontHandle.Push())
                    using (ImRaii.PushColor(ImGuiCol.Text, 0xFFAA55FF)) {
                        ImGui.SameLine();
                        ImGui.Text(FontAwesomeIcon.ArrowLeft.ToIconString());
                    }

                    if (ImGui.IsItemHovered()) {
                        ImGui.SetTooltip("Active Character");
                    }
                }
                
                if (ImGui.BeginPopupContextItem(id)) {
                    if (ImGui.Selectable($"从设置中移除“{name} @ {world.Value.Name.ExtractText()}”")) {
                        characters.Remove(name);
                        if (selectedCharacter == characterConfig) selectedCharacter = null;
                        if (characters.Count == 0) {
                            config.WorldCharacterDictionary.Remove(worldId);
                        }
                    }
                    
                    if (PluginService.PlayerState.ContentId != 0 && ImGui.Selectable($"Identify as '{name} @ {world.Value.Name.ExtractText()}'")) {
                        config.IdentifyAs[PluginService.PlayerState.ContentId] = (name, world.Value.RowId);
                    }

                    ImGui.EndPopup();
                }
            }

            ImGuiHelpers.ScaledDummy(10);
        }

        if (Plugin.IsDebug && Plugin.IpcAssignedData.Count > 0) {
            ImGui.TextDisabled("[DEBUG] IPC Assignments");
            ImGuiExt.Separator();

            foreach (var (objectId, ipcCharacterConfig) in Plugin.IpcAssignedData) {
                var ipcAssignedObject = Utils.GetGameObjectById(objectId);
                if (ipcAssignedObject == null) continue;
                if (!ipcAssignedObject->IsCharacter()) continue;
                var ipcAssignedCharacter = (Character*)ipcAssignedObject;
                if (ipcAssignedCharacter->HomeWorld == ushort.MaxValue) continue;

                var name = SeString.Parse(ipcAssignedObject->Name).TextValue;
                var worldId = ipcAssignedCharacter->HomeWorld;

                var world = PluginService.Data.GetExcelSheet<World>()?.GetRow(worldId);
                if (world == null) continue;
                if (ImGui.Selectable($"{name}##{world.Value.Name.ExtractText()}##ipc", selectedName == name && selectedWorld == worldId)) {
                    selectedCharacter = ipcCharacterConfig;
                    selectedName = name;
                    selectedWorld = world.Value.RowId;
                    newName = string.Empty;
                    newWorld = 0;
                    selectedGroup = null;
                    petGroupSelected = false;
                }

                ImGui.SameLine();
                ImGui.TextDisabled(world.Value.Name.ToDalamudString().TextValue);
            }

            ImGuiHelpers.ScaledDummy(10);
        }

        ImGui.TextDisabled("宠物组");
        ImGuiExt.Separator();
        using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.ParsedGrey, config.PetGroup.Enabled == false)) {
            if (ImGui.Selectable("宠物与召唤物", petGroupSelected)) {
                selectedCharacter = null;
                selectedName = string.Empty;
                selectedWorld = 0;
                newName = string.Empty;
                newWorld = 0;
                selectedGroup = null;
                petGroupSelected = true;
            }
        }

        ImGuiHelpers.ScaledDummy(10);

        if (config.Groups.Count > 0) {
            ImGui.TextDisabled($"组分配");
            ImGuiExt.Separator();
            var arr = config.Groups.ToArray();

            for (var i = 0; i < arr.Length; i++) {
                var filterConfig = arr[i];
                using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.ParsedGrey, filterConfig.Enabled == false)) {
                    if (ImGui.Selectable($"{filterConfig.Label}##filterConfig_{i}", selectedGroup == filterConfig)) {
                        selectedCharacter = null;
                        selectedName = string.Empty;
                        selectedWorld = 0;
                        newName = string.Empty;
                        newWorld = 0;
                        selectedGroup = filterConfig;
                        petGroupSelected = false;
                        selectedGroup.Characters.RemoveAll(c => string.IsNullOrWhiteSpace(c.Name));
                    }
                }

                if (ImGui.BeginPopupContextItem($"{filterConfig.Label}##filterConfig_{i}")) {
                    if (config.Groups.Count > 1) {
                        if (i > 0) {
                            if (ImGui.Selectable($"上移")) {
                                config.Groups.Remove(filterConfig);
                                config.Groups.Insert(i - 1, filterConfig);
                            }
                        }

                        if (i < config.Groups.Count - 1) {
                            if (ImGui.Selectable($"下移")) {
                                config.Groups.Remove(filterConfig);
                                config.Groups.Insert(i + 1, filterConfig);
                            }
                        }

                        ImGuiExt.Separator();
                    }

                    ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetColorU32(ImGui.GetIO().KeyShift ? ImGuiCol.Text : ImGuiCol.TextDisabled));
                    if (ImGui.Selectable($"删除组 '{filterConfig.Label}'") && ImGui.GetIO().KeyShift) {
                        if (selectedGroup == filterConfig) selectedGroup = null;
                        config.Groups.Remove(filterConfig);
                    }

                    ImGui.PopStyleColor();
                    if (!ImGui.GetIO().KeyShift && ImGui.IsItemHovered()) {
                        ImGui.SetTooltip("按住SHIFT键点击删除。");
                    }

                    ImGui.EndPopup();
                }
            }

            ImGuiHelpers.ScaledDummy(10);
        }
    }

    private unsafe void DrawPetGroup(PetGroupConfig group) {
        if (ImGui.Checkbox("启用宠物组", ref group.Enabled)) {
            Plugin.RequestUpdateAll();
        }

        ImGui.SameLine();
        ImGuiComponents.HelpMarker("匹配到的宠物和召唤物优先于角色名称分配和组分配。\n只处理已经被换成人类模型的对象。\n情感动作偏移和月海同步不会套用。");

        if (!group.Enabled) {
            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.DalamudRed, "此配置已禁用。");
        }

        if (ImGui.Checkbox("所有已转为人类的宠物/召唤物使用装备偏移", ref group.ApplyEquipmentOffsetToAll)) {
            Plugin.RequestUpdateAll();
        }

        ImGui.SameLine();
        ImGuiComponents.HelpMarker("没有单独条目时，直接使用模型上的高跟偏移参数。\n这些对象不再走名称分配和组分配。\n模型没有写偏移时，高度为 0。\n不受“使用模型指定的偏移值”开关影响。");

        ImGuiExt.Separator();
        ImGui.Text("按名称指定");
        ImGui.SameLine();
        ImGuiComponents.HelpMarker("最终偏移 = 基础偏移 + 装备偏移。\n飘在空中的宠物可以把基础偏移设为负数，让他们落到地面，同时保留鞋子高度。\n宠物按游戏中的名字匹配；从宠物列表选择的是原名，改过名字的宠物也会对上原名。\n召唤物按当前显示的名字匹配。");

        ImGui.SetNextItemWidth(ImGuiHelpers.GlobalScale * 280);
        if (ImGui.BeginCombo("##petPicker", "添加宠物或召唤物", ImGuiComboFlags.HeightLargest)) {
            if (ImGui.IsWindowAppearing()) {
                petPickerSearch = string.Empty;
                ImGui.SetKeyboardFocusHere();
            }

            EnsurePetNameCatalog();
            ImGui.SetNextItemWidth(ImGuiHelpers.GlobalScale * 260);
            ImGui.InputTextWithHint("##petSearch", "搜索...", ref petPickerSearch, 64);
            var searchWidth = ImGui.GetItemRectSize().X;
            ImGuiExt.Separator();

            if (ImGui.BeginChild("petPickerScroll", new Vector2(searchWidth, ImGuiHelpers.GlobalScale * 250))) {
                var present = new List<(string Name, PetAssignmentKind Kind)>();
                CollectPresentPets(present);
                var searching = !string.IsNullOrWhiteSpace(petPickerSearch);
                var shown = 0;

                void Entry(string name, PetAssignmentKind kind, string scope) {
                    if (!ImGui.Selectable($"{PetKindLabel(kind)}  {name}##pick_{scope}_{kind}_{name}")) return;
                    if (group.Assignments.Any(a => a.Kind == kind && a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) {
                        ImGui.CloseCurrentPopup();
                        return;
                    }

                    group.Assignments.Add(new PetAssignment { Name = name, Kind = kind });
                    Plugin.RequestUpdateAll();
                    ImGui.CloseCurrentPopup();
                }

                int ListNames(IReadOnlyList<string> names, PetAssignmentKind kind) {
                    var count = 0;
                    foreach (var name in names) {
                        if (!name.Contains(petPickerSearch, StringComparison.CurrentCultureIgnoreCase)) continue;
                        Entry(name, kind, "sheet");
                        if (++count >= 40) break;
                    }

                    return count;
                }

                foreach (var actor in present) {
                    if (searching && !actor.Name.Contains(petPickerSearch, StringComparison.CurrentCultureIgnoreCase)) continue;
                    if (shown == 0) ImGui.TextDisabled("当前");
                    Entry(actor.Name, actor.Kind, "now");
                    shown++;
                }

                if (!searching) {
                    ImGui.TextDisabled("输入名称以搜索全部宠物和召唤物");
                } else {
                    ImGui.TextDisabled("宠物");
                    shown += ListNames(companionNameCatalog!, PetAssignmentKind.Companion);
                    ImGui.TextDisabled("召唤物");
                    shown += ListNames(summonNameCatalog!, PetAssignmentKind.Summon);
                }

                if (searching && shown == 0) ImGui.TextDisabled("没有匹配的名称");
            }

            ImGui.EndChild();
            ImGui.EndCombo();
        }

        if (group.Assignments.Count == 0) {
            ImGui.TextDisabled("还没有单独指定的宠物或召唤物。");
            return;
        }

        ImGuiHelpers.ScaledDummy(6);
        if (ImGui.BeginTable("petAssignments", 4, ImGuiTableFlags.SizingStretchProp)) {
            ImGui.TableSetupColumn("类型", ImGuiTableColumnFlags.WidthFixed, 72 * ImGuiHelpers.GlobalScale);
            ImGui.TableSetupColumn("名称", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("基础偏移", ImGuiTableColumnFlags.WidthFixed, 240 * ImGuiHelpers.GlobalScale);
            ImGui.TableSetupColumn("##petDelete", ImGuiTableColumnFlags.WidthFixed, 28 * ImGuiHelpers.GlobalScale);
            ImGui.TableHeadersRow();

            var removeAt = -1;
            for (var i = 0; i < group.Assignments.Count; i++) {
                var entry = group.Assignments[i];
                ImGui.PushID($"pet_assignment_{i}");
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(PetKindLabel(entry.Kind));
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(entry.Name);
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                if (ImGuiExt.FloatEditor("##petBase", ref entry.BaseOffset, 0.001f, resetValue: 0f)) {
                    Plugin.RequestUpdateAll();
                }

                ImGui.TableNextColumn();
                if (ImGuiComponents.IconButton(FontAwesomeIcon.Trash)) removeAt = i;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("移除");
                ImGui.PopID();
            }

            ImGui.EndTable();
            if (removeAt >= 0) {
                group.Assignments.RemoveAt(removeAt);
                Plugin.RequestUpdateAll();
            }
        }
    }

    private static string PetKindLabel(PetAssignmentKind kind) => kind == PetAssignmentKind.Companion ? "宠物" : "召唤物";

    private static List<string> DistinctNames(IEnumerable<string>? names) {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        if (names == null) return list;
        foreach (var name in names) {
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name)) continue;
            list.Add(name);
        }

        list.Sort(StringComparer.CurrentCultureIgnoreCase);
        return list;
    }

    private void EnsurePetNameCatalog() {
        if (companionNameCatalog != null && summonNameCatalog != null) return;
        companionNameCatalog = DistinctNames(PluginService.Data.GetExcelSheet<Lumina.Excel.Sheets.Companion>()?.Select(row => row.Singular.ExtractText()));
        summonNameCatalog = DistinctNames(PluginService.Data.GetExcelSheet<BNpcName>()?.Select(row => row.Singular.ExtractText()));
    }

    private static unsafe void CollectPresentPets(List<(string Name, PetAssignmentKind Kind)> into) {
        var seen = new HashSet<(PetAssignmentKind Kind, string Name)>();
        foreach (var actor in PluginService.Objects) {
            if (actor == null) continue;
            var obj = (GameObject*)actor.Address;
            if (!PetGroupConfig.TryGetKind(obj, out var kind)) continue;
            var name = actor.Name.TextValue;
            if (string.IsNullOrWhiteSpace(name) || !seen.Add((kind, name))) continue;
            into.Add((name, kind));
        }
    }

    private void ShowDebugInfo() {
        if (Plugin.IsDebug && ImGui.TreeNode("DEBUG INFO")) {
            try {
                var activePlayer = PluginService.Objects.FirstOrDefault(t => t is IPlayerCharacter playerCharacter && playerCharacter.Name.TextValue == selectedName && playerCharacter.HomeWorld.RowId == selectedWorld);

                if (activePlayer is not IPlayerCharacter pc) {
                    ImGui.TextDisabled("角色当前不存在于世界中。");
                    return;
                }

                ImGui.TextDisabled($"角色：{pc:X8}");
                if (ImGui.IsItemClicked()) ImGui.SetClipboardText($"{pc.Address:X}");

                unsafe {
                    var obj = (GameObject*)activePlayer.Address;
                    var character = (Character*)obj;
                    Util.ShowStruct(character);
                    var realPosition = obj->Position;
                    if (obj->DrawObject == null) {
                        ImGui.TextDisabled("角色当前没有被绘制。");
                        return;
                    }

                    var drawPosition = obj->DrawObject->Object.Position;

                    ImGui.Text($"实际 Y 位置： {realPosition.Y}");
                    ImGui.Text($"绘制 Y 位置: {drawPosition.Y}");
                    if (ImGui.IsItemClicked()) {
                        ImGui.SetClipboardText($"{(ulong)(&obj->DrawObject->Object.Position.Y):X}");
                    }

                    ImGui.Text($"活动偏移量：{drawPosition.Y - realPosition.Y}");
                    // ImGui.Text($"Expected Offset: {plugin.GetOffset(obj)}");

                    ImGui.Text($"高度：{obj->GetHeight()}");
                    ImGui.Text($"模式：{character->Mode}, {character->ModeParam}");

                    ImGui.Text($"对象类型：{obj->DrawObject->Object.GetObjectType()}");
                    if (obj->DrawObject->Object.GetObjectType() == ObjectType.CharacterBase) {
                        var characterBase = (CharacterBase*)obj->DrawObject;
                        ImGui.Text($"模型类型：{characterBase->GetModelType()}");
                        if (characterBase->GetModelType() == CharacterBase.ModelType.Human) {
                            var human = (Human*)obj->DrawObject;
                            ImGui.Text("激活模型：");
                            ImGui.Indent();
                            ImGui.Text("身体：");
                            ImGui.Indent();
                            ImGui.Text($"ID: {human->Top.Id}, {human->Top.Variant}");
                            ImGui.Text($"名称：{GetModelName(human->Top.Id, ModelSlot.Top, true) ?? "不替换脚部"}");
                            ImGui.Text($"路径：{Plugin.GetModelPath(human, ModelSlot.Top)}");
                            ImGui.Unindent();
                            ImGui.Text("腿部：");
                            ImGui.Indent();
                            ImGui.Text($"ID: {human->Legs.Id}, {human->Legs.Variant}");
                            ImGui.Text($"名称：{GetModelName(human->Legs.Id, ModelSlot.Legs, true) ?? "不替换脚部"}");
                            ImGui.Text($"路径：{Plugin.GetModelPath(human, ModelSlot.Legs)}");
                            ImGui.Unindent();
                            ImGui.Text("脚部：");
                            ImGui.Indent();
                            ImGui.Text($"ID: {human->Feet.Id}, {human->Feet.Variant}");
                            ImGui.Text($"名称：{GetModelName(human->Feet.Id, ModelSlot.Feet)}");
                            ImGui.Text($"路径：{Plugin.GetModelPath(human, ModelSlot.Feet)}");
                            ImGui.Unindent();

                            ImGui.Unindent();
                        } else {
                            ImGui.TextDisabled("玩家不是一个“人类”");
                        }
                    } else {
                        ImGui.TextDisabled("玩家不是一个“角色”");
                    }
                }
            } finally {
                ImGui.TreePop();
            }
        }
    }

    public override void Draw() {
        checkboxSize = ImGui.GetTextLineHeight() + ImGui.GetStyle().FramePadding.Y * 2;

        hiddenStopwatch.Restart();
        if (notVisibleWarningCancellationTokenSource != null) {
            notVisibleWarningCancellationTokenSource.Cancel();
            notVisibleWarningCancellationTokenSource = null;
        }

        if (!config.Enabled) {
            ImGui.PushStyleColor(ImGuiCol.Button, ImGuiColors.DalamudRed * new Vector4(1, 1, 1, 0.3f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, ImGuiColors.DalamudRed * new Vector4(1, 1, 1, 0.3f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ImGuiColors.DalamudRed * new Vector4(1, 1, 1, 0.3f));
            ImGui.Button($"{plugin.Name} 当前已禁用。不会应用任何偏移值。", new Vector2(ImGui.GetContentRegionAvail().X, 32 * ImGuiHelpers.GlobalScale));
            ImGui.PopStyleColor(3);
        }

        ImGui.BeginGroup();
        {
            if (ImGui.BeginChild("character_select", ImGuiHelpers.ScaledVector2(120, 0) - iconButtonSize with { X = 0 }, true)) {
                DrawCharacterList();
            }

            ImGui.EndChild();

            var charaListPos = ImGui.GetItemRectSize().X;

            if (PluginService.Objects.LocalPlayer != null) {
                if (ImGuiComponents.IconButton(FontAwesomeIcon.User)) {
                    if (PluginService.Objects.LocalPlayer != null) {

                        var name = PluginService.Objects.LocalPlayer.Name.TextValue;
                        var world = PluginService.Objects.LocalPlayer.HomeWorld.RowId;

                        if (config.IdentifyAs.TryGetValue(PluginService.PlayerState.ContentId, out var identity)) {
                            name = identity.Item1;
                            world = identity.Item2;
                        }
                        
                        config.TryAddCharacter(name, world);
                    }
                }

                if (ImGui.IsItemHovered()) ImGui.SetTooltip("添加你的当前角色");

                ImGui.SameLine();
                if (ImGuiComponents.IconButton(FontAwesomeIcon.DotCircle)) {
                    if (PluginService.Targets.Target is IPlayerCharacter pc) {
                        config.TryAddCharacter(pc.Name.TextValue, pc.HomeWorld.RowId);
                    }
                }

                if (ImGui.IsItemHovered()) ImGui.SetTooltip("添加当前选中角色");
                ImGui.SameLine();
            }

            if (ImGuiComponents.IconButton(FontAwesomeIcon.PeopleGroup)) {
                if (new GroupConfig().Initialize() is GroupConfig newGroup) {
                    selectedCharacter = null;
                    selectedName = string.Empty;
                    selectedWorld = 0;
                    newName = string.Empty;
                    newWorld = 0;
                    selectedGroup = newGroup;
                    petGroupSelected = false;
                    config.Groups.Add(newGroup);
                }
            }

            if (ImGui.IsItemHovered()) ImGui.SetTooltip("新建组分配");
            ImGui.SameLine();

            if (ImGuiComponents.IconButton(FontAwesomeIcon.Cog)) {
                selectedCharacter = null;
                selectedName = string.Empty;
                selectedWorld = 0;
                newName = string.Empty;
                newWorld = 0;
                selectedGroup = null;
                petGroupSelected = false;
            }

            if (ImGui.IsItemHovered()) ImGui.SetTooltip("插件选项");
            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Save)) { 
                Plugin.SaveConfig();
            }

            if (ImGui.IsItemHovered()) {
                using (ImRaii.Tooltip()) {
                    ImGui.Text("手动保存插件配置");
                    ImGui.Separator();
                    ImGui.Text("这通常不是必需的，但在某些情况下\n可能会有帮助。");
                }
            }

            iconButtonSize = ImGui.GetItemRectSize() + ImGui.GetStyle().ItemSpacing;

            if (!config.HideKofi) {
                ImGui.SameLine();
                if (kofiButtonOffset > 0) ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), charaListPos - kofiButtonOffset + ImGui.GetStyle().WindowPadding.X));
                if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Coffee, "支持", new Vector4(1, 0.35f, 0.35f, 1f), new Vector4(1, 0.35f, 0.35f, 0.9f), new Vector4(1, 0.35f, 0.35f, 75f))) {
                    Util.OpenLink("https://ko-fi.com/Caraxi");
                }

                if (ImGui.IsItemHovered()) {
                    ImGui.SetTooltip("到Ko-fi支持");
                }

                kofiButtonOffset = ImGui.GetItemRectSize().X;
            }
        }
        ImGui.EndGroup();

        ImGui.SameLine();
        if (ImGui.BeginChild("character_view", ImGuiHelpers.ScaledVector2(0), true)) {
            if (selectedCharacter != null) {
                ShowDebugInfo();
                DrawCharacterView(selectedCharacter);
            } else if (petGroupSelected) {
                DrawPetGroup(config.PetGroup);
            } else if (selectedGroup != null) {
                if (ImGui.Checkbox($"为组启用偏移", ref selectedGroup.Enabled)) {
                    Plugin.RequestUpdateAll();
                }

                if (selectedGroup is { Enabled: false }) {
                    ImGui.SameLine();
                    ImGui.TextColored(ImGuiColors.DalamudRed, "此配置已禁用。");
                }

                ImGui.InputText("组标签", ref selectedGroup.Label, 50);
                ImGuiExt.Separator();
                ImGui.Text("按性别将此组应用到角色：");
                ImGui.Indent();

                if (ImGui.Checkbox("男性模型", ref selectedGroup.MatchMasculine)) {
                    if (selectedGroup is { MatchFeminine: false, MatchMasculine: false }) {
                        selectedGroup.MatchFeminine = true;
                    }
                }

                if (ImGui.Checkbox("女性模型", ref selectedGroup.MatchFeminine)) {
                    if (selectedGroup is { MatchFeminine: false, MatchMasculine: false }) {
                        selectedGroup.MatchMasculine = true;
                    }
                }

                ImGui.Unindent();

                ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(selectedGroup.Clans.Count == 0 ? ImGui.GetColorU32(ImGuiCol.TextDisabled) : ImGui.GetColorU32(ImGuiCol.Text)), "按种族将此组应用到角色：");

                if (selectedGroup.Clans.Count == 0) {
                    ImGui.SameLine();
                    ImGuiComponents.HelpMarker($"此组将应用于所有角色{(selectedGroup.MatchFeminine && selectedGroup.MatchMasculine ? "" : selectedGroup.MatchFeminine ? "（女性模型）" : "（男性模型）")} 因为还没有选择种族。");
                }

                ImGui.Indent();
                if (ImGui.BeginTable("clanTable", 4)) {
                    foreach (var clan in PluginService.Data.GetExcelSheet<Tribe>()!) {
                        if (clan.RowId == 0) continue;

                        var isEnabled = selectedGroup.Clans.Count == 0 || selectedGroup.Clans.Contains(clan.RowId);

                        ImGui.TableNextColumn();

                        ImGui.PushStyleColor(ImGuiCol.CheckMark, ImGui.GetColorU32(selectedGroup.Clans.Count == 0 ? ImGuiCol.TextDisabled : ImGuiCol.Text));
                        if (ImGui.Checkbox($"{clan.Masculine.ToDalamudString().TextValue}", ref isEnabled)) {
                            if (selectedGroup.Clans.Contains(clan.RowId)) {
                                selectedGroup.Clans.Remove(clan.RowId);
                            } else {
                                selectedGroup.Clans.Add(clan.RowId);
                            }
                        }

                        ImGui.PopStyleColor();
                    }

                    ImGui.EndTable();
                }

                ImGui.Unindent();

                if (ImGui.CollapsingHeader("名称匹配")) {
                    var nameMatchCharacter = -1;
                    foreach (var c in selectedGroup.Characters.ToArray()) {
                        ImGui.PushID($"group_character_{++nameMatchCharacter}");

                        ImGui.SetNextItemWidth(ImGuiHelpers.GlobalScale * 140);
                        ImGui.InputText("##name", ref c.Name, 32);

                        ImGui.SameLine();
                        ImGui.SetNextItemWidth(ImGuiHelpers.GlobalScale * 140);
                        if (ImGui.BeginCombo("##world", c.World == ushort.MaxValue ? "非玩家" : PluginService.Data.GetExcelSheet<World>()?.GetRowOrDefault(c.World)?.Name.ExtractText() ?? $"世界#{c.World}", ImGuiComboFlags.HeightLargest)) {
                            var appearing = ImGui.IsWindowAppearing();

                            if (appearing) {
                                groupNameMatchingWorldSearch = string.Empty;
                                ImGui.SetKeyboardFocusHere();
                            }

                            ImGui.SetNextItemWidth(ImGuiHelpers.GlobalScale * 140);
                            ImGui.InputTextWithHint("##search", "搜索...", ref groupNameMatchingWorldSearch, 25);
                            var s = ImGui.GetItemRectSize();
                            ImGuiExt.Separator();

                            if (ImGui.BeginChild("worldScroll", new Vector2(s.X, ImGuiHelpers.GlobalScale * 250))) {
                                var lastDc = uint.MaxValue;

                                void World(string name, uint worldId, WorldDCGroupType? dc = null) {
                                    if (!string.IsNullOrWhiteSpace(groupNameMatchingWorldSearch)) {
                                        if (!name.Contains(groupNameMatchingWorldSearch, StringComparison.InvariantCultureIgnoreCase)) return;
                                    }

                                    if (dc != null) {
                                        if (lastDc != dc.Value.RowId) {
                                            lastDc = dc.Value.RowId;
                                            ImGui.TextDisabled($"{dc.Value.Name.ExtractText()}");
                                        }
                                    }

                                    if (ImGui.Selectable($"    {name}", c.World == worldId)) {
                                        c.World = worldId;
                                        ImGui.CloseCurrentPopup();
                                    }

                                    if (appearing && c.World == worldId) {
                                        ImGui.SetScrollHereY();
                                    }
                                }

                                World("非玩家", ushort.MaxValue);
                                foreach (var w in PluginService.Data.GetExcelSheet<World>()!.Where(w => w.IsPlayerWorld()).OrderBy(w => w.DataCenter.Value.Name.ExtractText()).ThenBy(w => w.Name.ExtractText())) {
                                    World(w.Name.ExtractText(), w.RowId, w.DataCenter.Value);
                                }
                            }

                            ImGui.EndChild();
                            ImGui.EndCombo();
                        }

                        ImGui.SameLine();
                        if (ImGuiComponents.IconButton(FontAwesomeIcon.Trash)) {
                            selectedGroup.Characters.RemoveAt(nameMatchCharacter);
                        }

                        ImGui.PopID();
                    }

                    ImGui.PushID($"group_character_{++nameMatchCharacter}");
                    ImGui.SetNextItemWidth(ImGuiHelpers.GlobalScale * 140);
                    if (ImGui.InputText("##name", ref groupNameMatchingNewInput, 32)) {
                        var c = new GroupCharacter() { Name = groupNameMatchingNewInput };
                        selectedGroup.Characters.Add(c);
                        groupNameMatchingNewInput = string.Empty;
                    }
                    
                    if (PluginService.Objects.LocalPlayer != null) {
                        ImGui.SameLine();
                        if (ImGuiComponents.IconButton(FontAwesomeIcon.User)) {
                            if (PluginService.Objects.LocalPlayer != null) {
                                var c = new GroupCharacter { Name = PluginService.Objects.LocalPlayer.Name.TextValue, World = PluginService.Objects.LocalPlayer.HomeWorld.RowId };
                                if (!selectedGroup.Characters.Any(ec => ec.Name == c.Name && ec.World == c.World)) {
                                    selectedGroup.Characters.Add(c);
                                }
                            }
                        }

                        if (ImGui.IsItemHovered()) ImGui.SetTooltip("添加当前玩家");

                        ImGui.SameLine();
                        if (ImGuiComponents.IconButton(FontAwesomeIcon.DotCircle)) {
                            var target = PluginService.Targets.SoftTarget ?? PluginService.Targets.Target;
                            if (target != null) {
                                var c = new GroupCharacter { Name = target.Name.TextValue, World = target is IPlayerCharacter pc ? pc.HomeWorld.RowId : ushort.MaxValue };
                                if (!selectedGroup.Characters.Any(ec => ec.Name == c.Name && ec.World == c.World)) {
                                    selectedGroup.Characters.Add(c);
                                }
                            }
                        }

                        if (ImGui.IsItemHovered()) ImGui.SetTooltip("添加目标玩家");
                        ImGui.SameLine();
                    }
                    
                    ImGui.PopID();
                }

                ImGuiExt.Separator();
                DrawCharacterView(selectedGroup);
            } else {
                var changelogVisible = Changelog.Show(config);

                ImGui.Text("SimpleHeels 选项");

                if (!changelogVisible) {
                    ImGui.SameLine();
                    ImGui.SetCursorPosX(ImGui.GetContentRegionMax().X - ImGui.CalcTextSize("changelogs").X - ImGui.GetStyle().FramePadding.X * 2);
                    if (ImGui.SmallButton("查看更新日志")) {
                        config.DismissedChangelog = 0f;
                    }
                }

                ImGuiExt.Separator();

                if (ImGui.Checkbox("启用", ref config.Enabled)) {
                    Plugin.RequestUpdateAll();
                }

                ImGui.SameLine();
                ImGuiComponents.HelpMarker("可以使用命令来切换：\n\t/heels toggle\n\t/heels enable\n\t/heels disable");
                ImGui.Checkbox("隐藏Ko-fi支持按钮", ref config.HideKofi);
                if (ImGui.Checkbox("使用模型指定的偏移值", ref config.UseModelOffsets)) {
                    Plugin.RequestUpdateAll();
                }

                ImGui.SameLine();
                ImGuiComponents.HelpMarker("允许模组作者为修改后的物品指定偏移值。\n单击获取更多信息。");
                if (ImGui.IsItemClicked()) {
                    Util.OpenLink("https://github.com/Caraxi/SimpleHeels/blob/master/modguide.md");
                }
                
                if (config.UseModelOffsets) {
                    ImGui.SameLine();
                    ImGui.Dummy(new Vector2(15, 1) * ImGuiHelpers.GlobalScale);
                    ImGui.SameLine();
                    ImGui.Checkbox("启用模型偏移的“复制属性”按钮。", ref config.CopyAttributeButton);
                }

                ImGui.Checkbox("将偏移应用于宠物", ref config.ApplyToMinions);
                ImGui.SameLine();
                ImGuiComponents.HelpMarker("允许将组分配的偏移应用于宠物。\n这只有在使用另一个插件（如Glamourer）将宠物转换为人类后才生效。\n情感动作偏移和月海同步不会对宠物起作用。\n宠物组匹配到的对象以宠物组为准。");

                ImGui.Checkbox("同步静态宠物位置", ref config.ApplyStaticMinionPositions);
                ImGui.SameLine();
                ImGuiComponents.HelpMarker("当你正在通过月海同步器同步你的偏移值时，允许发送和接收静态宠物的位置。\n他人也须启用了此选项才能看到效果。\n仅适用于不会移动的宠物，比如软软垫子和浪人的篝火。");

                ImGui.Checkbox("启用宠物位置坐标轴", ref config.MinionGizmo);
                ImGui.SameLine();

                ImGui.TextDisabled("临时偏移窗口打开时显示坐标轴，按住");
                ImGui.SameLine();
                if (HotkeyHelper.DrawHotkeyConfigEditor("##MinionGizmoDisplayHotkey", config.MinionGizmoHotkey, out var newMinionGizmoHotkey)) {
                    config.MinionGizmoHotkey = newMinionGizmoHotkey;
                }
                ImGui.SameLine();
                ImGui.TextDisabled("以显示。");
                
                ImGui.Checkbox("情感动作使用精确定位", ref config.UsePrecisePositioning);
                ImGui.SameLine();
                ImGuiComponents.HelpMarker("调整其他玩家的偏移，以更好地匹配他们在游戏中实际看到的位置。\n\n默认情况下，游戏在显示其他玩家所在位置时缺乏精确度，此选项可帮助对齐未绑定在椅子或床上的其他情感动作。");
                
                ImGui.Checkbox("创建新条目时优先显示模型路径", ref config.PreferModelPath);

                ImGui.Checkbox("显示加号/减号按钮来调整偏移值", ref config.ShowPlusMinusButtons);
                using (ImRaii.Disabled(!config.ShowPlusMinusButtons))
                using (ImRaii.PushIndent()) {
                    ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
                    ImGui.SliderFloat("加号/减号按钮调整值", ref config.PlusMinusDelta, 0.0001f, 0.01f, "%.4f", ImGuiSliderFlags.AlwaysClamp);
                }

                ImGui.Checkbox("按住SHIFT+右键点击偏移输入框可以重置数值", ref config.RightClickResetValue);
                ImGui.Checkbox("显示角色重命名和复制UI", ref config.ShowCopyUi);
                ImGui.Checkbox("显示特殊选项", ref config.ShowSpecialOptions);

                ImGuiExt.Separator();
                ImGui.Text("绕过卫月框架的插件UI隐藏机制：");
                ImGui.Indent();
                if (ImGui.Checkbox("进入集体动作时", ref config.ConfigInGpose)) {
                    PluginService.PluginInterface.UiBuilder.DisableGposeUiHide = config.ConfigInGpose;
                }

                if (ImGui.Checkbox("进入过场动画时", ref config.ConfigInCutscene)) {
                    PluginService.PluginInterface.UiBuilder.DisableCutsceneUiHide = config.ConfigInCutscene;
                }

                ImGui.Unindent();
                ImGuiExt.Separator();
                ImGui.Text("临时偏移");
                ImGui.SameLine();
                using (ImRaii.PushFont(UiBuilder.IconFont)) {
                    ImGui.TextColored(ImGuiColors.DalamudWhite, FontAwesomeIcon.InfoCircle.ToIconString());
                }

                if (ImGui.IsItemHovered()) {
                    
                    ImGui.BeginTooltip();
                    
                    ImGuiExt.TextWrapped(350, "临时偏移允许您在不更改配置的情况下调整当前偏移。当您开始、结束一个循环的情感动作时，或者使用“重置偏移”按钮手动重置时，偏移将自动重置。");
                    
                    ImGui.EndTooltip();
                }
                
                using (ImRaii.PushIndent())
                using (ImRaii.PushId("TempOffsets")) {
                    ImGui.Checkbox("显示编辑窗口", ref config.TempOffsetWindowOpen);
                    ImGui.SameLine();
                    ImGui.TextDisabled("使用命令切换");
                    ImGui.SameLine();
                    ImGui.TextColored(ImGuiColors.DalamudViolet, "/heels temp");
                    ImGui.Checkbox("显示提示", ref config.TempOffsetWindowTooltips);
                    ImGui.Checkbox("窗口锁定", ref config.TempOffsetWindowLock);
                    ImGui.Checkbox("将窗口限制在《最终幻想14》窗口内", ref config.TempOffsetWindowLockInViewport);
                    using (ImRaii.Disabled(config.TempOffsetWindowLock == false)) {
                        ImGui.Checkbox("窗口透明", ref config.TempOffsetWindowTransparent);
                    }

                    ImGui.Checkbox("显示加号/减号按钮", ref config.TempOffsetWindowPlusMinus);
                    ImGui.Checkbox("启用俯仰/横滚", ref config.TempOffsetPitchRoll);
                    
                    ImGui.Checkbox("显示坐标轴工具", ref config.TempOffsetShowGizmo);
                    ImGui.SameLine();

                    ImGui.TextDisabled("在临时偏移窗口打开时，Gizmo 显示条件为：");
                    ImGui.SameLine();
                    if (HotkeyHelper.DrawHotkeyConfigEditor("##GizmoDisplayHotkey", config.TempOffsetGizmoHotkey, out var newHotkey)) {
                        config.TempOffsetGizmoHotkey = newHotkey;
                    }
                    ImGui.SameLine();
                    ImGui.TextDisabled("按下绑定键。");
                    
                }


                ImGuiExt.Separator();
                
                ImGuiExt.Separator();
                ImGui.Text("Live-Posing");
                ImGui.SameLine();
                using (ImRaii.PushFont(UiBuilder.IconFont)) {
                    ImGui.TextColored(ImGuiColors.DalamudWhite, FontAwesomeIcon.InfoCircle.ToIconString());
                }

                if (ImGui.IsItemHovered()) {
                    ImGui.BeginTooltip();
                    ImGuiExt.TextWrapped(350, "TODO: Live Posing Help");
                    ImGui.EndTooltip();
                }
                
                using (ImRaii.PushIndent())
                using (ImRaii.PushId("LivePoseConfig")) {

                    if (ImGui.Checkbox("启用LivePose", ref config.LivePoseEnabled)) {
                        plugin.SetupLivePose();
                    }
                }


                ImGuiExt.Separator();
                
                
                
                

#if DEBUG
                ImGui.Checkbox("[调试] 在启动时打开设置窗口", ref config.DebugOpenOnStartup);
#endif

                if (Plugin.IsDebug) {
                    if (ImGui.TreeNode("调试")) {
                        
                        // ImGui.Text($"Dalamud: {Util.GetGitHash()}- ClientStructs: {FFXIVClientStructs.ThisAssembly.Git.Commit}[{FFXIVClientStructs.ThisAssembly.Git.Commits}]");
                        
                        ImGui.Text("上次报告的数据：");
                        ImGui.Indent();
                        ImGui.Text(ApiProvider.LastReportedData);
                        ImGui.Unindent();

                        ImGui.TreePop();
                    }

                    if (ImGui.TreeNode("PERFORMANCE")) {
                        PerformanceMonitors.DrawTable();
                        ImGui.TreePop();
                    }
                }
                /*
                if (config.UseModelOffsets && ImGui.CollapsingHeader("模型偏移编辑器")) {
                    ShowModelEditor();
                }
                */
            }
        }

        ImGui.EndChild();
    }

    private void ShowModelEditor() {
        if (mdlEditorException != null) {
            ImGui.TextColored(ImGuiColors.DalamudRed, $"{mdlEditorException}");
        } else {
            ImGui.TextWrapped("这是一个非常简单的修改器，可以通过修改mdl文件来设置偏移值。");
            ImGui.Spacing();
            ImGui.Text("- 选择文件");
            ImGui.Text("- 设置偏移");
            ImGui.Text("- 保存修改后的文件");
            ImGui.Spacing();

            if (loadedFile != null) {
                var attributes = loadedFile.Attributes.ToList();

                ImGui.InputText("##loadedFile", ref loadedFilePath, 2048, ImGuiInputTextFlags.ReadOnly);
                var s = ImGui.GetItemRectSize();
                ImGui.SameLine();
                ImGui.Text("加载的文件");
                ImGui.Checkbox("使用TexTools安全属性", ref useTextoolSafeAttribute);

                ImGuiExt.FloatEditor("高跟鞋偏移", ref mdlEditorOffset, 0.001f, -1, 1, "%.5f", ImGuiSliderFlags.AlwaysClamp);
                var offset = attributes.FirstOrDefault(a => a.Length > 13 && a.StartsWith("heels_offset") && a[12] is '_' or '=');
                if (offset == null) {
                    ImGui.Text("模型未指定偏移值。");
                } else if (offset[12] == '_') {
                    var str = offset[13..].Replace("n_", "-").Replace('a', '0').Replace('b', '1').Replace('c', '2').Replace('d', '3').Replace('e', '4').Replace('f', '5').Replace('g', '6').Replace('h', '7').Replace('i', '8').Replace('j', '9').Replace('_', '.');
                    ImGui.Text($"当前偏移：{str}");
                } else {
                    ImGui.Text($"当前偏移值为：{offset[13..]}");
                }

                if (ImGui.Button("保存MDL文件")) {
                    if (_fileDialogManager == null) {
                        _fileDialogManager = new FileDialogManager();
                        PluginService.PluginInterface.UiBuilder.Draw += _fileDialogManager.Draw;
                    }

                    try {
                        _fileDialogManager.SaveFileDialog("保存MDL文件...", "MDL File{.mdl}", "output.mdl", ".mdl", (b, files) => {
                            attributes.RemoveAll(a => a.StartsWith("heels_offset"));
                            if (useTextoolSafeAttribute) {
                                var valueStr = mdlEditorOffset.ToString(CultureInfo.InvariantCulture).Replace("-", "n_").Replace(".", "_").Replace("0", "a").Replace("1", "b").Replace("2", "c").Replace("3", "d").Replace("4", "e").Replace("5", "f").Replace("6", "g").Replace("7", "h").Replace("8", "i").Replace("9", "j");

                                attributes.Add($"heels_offset_{valueStr}");
                            } else {
                                attributes.Add($"heels_offset={mdlEditorOffset.ToString(CultureInfo.InvariantCulture)}");
                            }

                            loadedFile.Attributes = attributes.ToArray();
                            var outputBytes = loadedFile.Write();
                            File.WriteAllBytes(files, outputBytes);
                            loadedFile = null;
                        }, Path.GetDirectoryName(loadedFilePath), true);
                    } catch (Exception ex) {
                        mdlEditorException = ex;
                    }
                }

                if (ImGui.Button("取消")) {
                    loadedFile = null;
                }
            } else {
                if (ImGui.Button("选择MDL文件")) {
                    if (_fileDialogManager == null) {
                        _fileDialogManager = new FileDialogManager();
                        PluginService.PluginInterface.UiBuilder.Draw += _fileDialogManager.Draw;
                    }

                    try {
                        _fileDialogManager.OpenFileDialog("选择MDL文件...", "MDL File{.mdl}", (b, files) => {
                            if (files.Count != 1) return;
                            loadedFilePath = files[0];
                            PluginService.Log.Info($"Loading MDL: {loadedFilePath}");

                            config.ModelEditorLastFolder = Path.GetDirectoryName(loadedFilePath) ?? string.Empty;
                            var bytes = File.ReadAllBytes(loadedFilePath);
                            loadedFile = new MdlFile(bytes);
                            var attributes = loadedFile.Attributes.ToList();
                            var offset = attributes.FirstOrDefault(a => a.StartsWith("heels_offset") && a.Length > 13);

                            if (offset != null) {
                                if (offset[12] == '_') {
                                    // TexTools safe attribute
                                    useTextoolSafeAttribute = true;

                                    var str = offset[13..].Replace("n_", "-").Replace('a', '0').Replace('b', '1').Replace('c', '2').Replace('d', '3').Replace('e', '4').Replace('f', '5').Replace('g', '6').Replace('h', '7').Replace('i', '8').Replace('j', '9').Replace('_', '.');

                                    if (!float.TryParse(str, CultureInfo.InvariantCulture, out mdlEditorOffset)) {
                                        mdlEditorOffset = 0;
                                    }
                                } else if (offset[12] == '=') {
                                    useTextoolSafeAttribute = false;
                                    if (!float.TryParse(offset[13..], CultureInfo.InvariantCulture, out mdlEditorOffset)) {
                                        mdlEditorOffset = 0;
                                    }
                                }
                            }
                        }, 1, config.ModelEditorLastFolder, true);
                    } catch (Exception ex) {
                        mdlEditorException = ex;
                    }
                }
            }
        }
    }

    private unsafe void DrawCharacterView(CharacterConfig? characterConfig) {
        if (characterConfig == null) return;

        var wearingMatchCount = 0;
        var usingDefault = true;

        GameObject* activeCharacter = null;
        Character* activeCharacterAsCharacter = null;
        IOffsetProvider? activeHeelConfig = null;

        if (characterConfig is GroupConfig gc) {
            var target = new[] { PluginService.Targets.SoftTarget, PluginService.Targets.Target, PluginService.Objects.LocalPlayer }.FirstOrDefault(t => t is ICharacter character && gc.Matches(((GameObject*)character.Address)->DrawObject, character.Name.TextValue, (character is IPlayerCharacter pc) ? pc.HomeWorld.RowId : ushort.MaxValue));
            if (target is ICharacter) {
                activeCharacter = (GameObject*)target.Address;
                activeCharacterAsCharacter = (Character*)activeCharacter;
                activeHeelConfig = characterConfig.GetFirstMatch(activeCharacterAsCharacter);
                if (target is IPlayerCharacter pc) {
                    ImGui.TextDisabled($"预览显示基于 {target.Name.TextValue} ({pc.HomeWorld.Value.Name.ExtractText()})");
                }
                else {
                    ImGui.TextDisabled($"预览显示基于 {target.Name.TextValue} (NPC)");
                }

                Plugin.RequestUpdateAll();
            }
        } else {
            var player =  PluginService.Objects.FirstOrDefault(t => t is IPlayerCharacter playerCharacter && ((playerCharacter.ObjectIndex == 0 && config.IdentifyAs.TryGetValue(PluginService.PlayerState.ContentId, out var identity)) ? (identity.Item1 == selectedName && identity.Item2 == selectedWorld) : (playerCharacter.Name.TextValue == selectedName && playerCharacter.HomeWorld.RowId == selectedWorld)));
            if (player is IPlayerCharacter) {
                activeCharacter = (GameObject*)player.Address;
                activeCharacterAsCharacter = (Character*)activeCharacter;
                activeHeelConfig = characterConfig.GetFirstMatch(activeCharacterAsCharacter);
                Plugin.NeedsUpdate[activeCharacter->ObjectIndex] = true;
            }
        }

        if (activeCharacter != null && Plugin.IpcAssignedData.TryGetValue(activeCharacter->EntityId, out var ipcCharacterConfig)) {
            characterConfig = ipcCharacterConfig;
        }

        if (characterConfig is IpcCharacterConfig) {
            ImGui.TextColored(ImGuiColors.DalamudYellow, "此角色的配置已由另一个插件分配。");
            if (Plugin.IsDebug && activeCharacter != null) {
                ImGui.SameLine();
                if (ImGui.SmallButton("清除IPC")) {
                    Plugin.IpcAssignedData.Remove(activeCharacter->EntityId);
                    selectedCharacter = null;
                    selectedWorld = 0;
                    selectedName = string.Empty;
                    return;
                }
            }
        }

        if (characterConfig is not IpcCharacterConfig && config.ShowCopyUi && newWorld != 0)
        {
            ImGui.InputText("角色名称", ref newName, 64);                        
            var homeWorldId = PluginService.Objects.LocalPlayer?.HomeWorld.RowId ?? 0;
                        
            if (newWorld == 0)
            {
                newWorld = homeWorldId;
            }
                        
            var worldName = (newWorld == homeWorldId || newWorld == 0)
                ? PluginService.Data.GetExcelSheet<World>()!.GetRow(homeWorldId).Name.ToDalamudString().TextValue
                : PluginService.Data.GetExcelSheet<World>()!.GetRow(newWorld)!.Name.ToDalamudString().TextValue;

            if (ImGui.BeginCombo("世界", worldName))
            {
                var lastDc = string.Empty;

                var worlds = PluginService.Data.GetExcelSheet<World>()!
                    .Where(w => w.IsPlayerWorld())
                    .OrderBy(w => w.RowId == homeWorldId ? 0 : 1)
                    .ThenBy(w => w.DataCenter.Value.Name.ExtractText() ?? string.Empty)
                    .ThenBy(w => w.Name.ToDalamudString().TextValue, StringComparer.OrdinalIgnoreCase);

                foreach (var world in worlds)
                {
                    if (lastDc != world.DataCenter.Value.Name.ExtractText())
                    {
                        ImGui.TextDisabled(world.DataCenter.Value.Name.ExtractText() ?? string.Empty);
                        lastDc = world.DataCenter.Value.Name.ExtractText() ?? string.Empty;
                    }

                    string worldDisplayText = $"{world.Name.ToDalamudString().TextValue} (ID: {world.RowId})";

                    if (ImGui.Selectable($"  {worldDisplayText}", world.RowId == newWorld))
                    {
                        newWorld = world.RowId;
                    }
                }

                ImGui.EndCombo();
            }

            using (ImRaii.Disabled(!ImGui.GetIO().KeyShift)) {
                if (ImGui.Button("创建组") && selectedCharacter != null) {
                    if (new GroupConfig { Label = $"组来自[{selectedName}@{worldName}]", HeelsConfig = selectedCharacter.HeelsConfig, EmoteConfigs = selectedCharacter.EmoteConfigs, Enabled = false }.Initialize() is GroupConfig group) {
                        var copy = JsonConvert.DeserializeObject<GroupConfig>(JsonConvert.SerializeObject(group));
                        if (copy != null) {
                            config.Groups.Add(copy);
                            selectedCharacter = null;
                            selectedName = string.Empty;
                            selectedWorld = 0;
                            selectedGroup = copy;
                            petGroupSelected = false;
                        }
                    }
                }
            }

            if (!ImGui.GetIO().KeyShift && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) {
                ImGui.SetTooltip("按住SHIFT键\n\n从该角色的配置中创建新的组分配。");
            }

            ImGui.SameLine();
            var isModified = newName != selectedName || newWorld != selectedWorld;
            {
                var newAlreadyExists = config.WorldCharacterDictionary.ContainsKey(newWorld) && config.WorldCharacterDictionary[newWorld].ContainsKey(newName);

                using (ImRaii.Disabled(isModified == false || newAlreadyExists)) {
                    if (ImGui.Button("重命名角色配置")) {
                        if (selectedCharacter != null && config.TryAddCharacter(newName, newWorld)) {
                            config.WorldCharacterDictionary[newWorld][newName] = selectedCharacter;
                            config.WorldCharacterDictionary[selectedWorld].Remove(selectedName);
                            if (config.WorldCharacterDictionary[selectedWorld].Count == 0) {
                                config.WorldCharacterDictionary.Remove(selectedWorld);
                            }

                            selectedName = newName;
                            selectedWorld = newWorld;
                        }
                    }
                }

                var moveHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);

                ImGui.SameLine();
                using (ImRaii.Disabled(isModified == false || newAlreadyExists)) {
                    if (ImGui.Button("复制角色配置")) {
                        if (config.TryAddCharacter(newName, newWorld)) {
                            var j = JsonConvert.SerializeObject(selectedCharacter);
                            config.WorldCharacterDictionary[newWorld][newName] = (JsonConvert.DeserializeObject<CharacterConfig>(j) ?? new CharacterConfig()).Initialize();
                        }
                    }
                }

                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) || moveHovered) {
                    using (ImRaii.Tooltip()) {
                        ImGui.Text(moveHovered ? "更改此配置分配的角色。" : "将此配置复制给另一个角色。");
                        if (!isModified) {
                            ImGui.TextColored(ImGuiColors.DalamudYellow, "更改上面选框/输入框中的角色名称或世界名称。");
                        } else if (newAlreadyExists) {
                            ImGui.TextColored(ImGuiColors.DalamudOrange, "新角色已拥有配置。");
                        }
                    }
                }

                if (isModified && newAlreadyExists) {
                    ImGui.SameLine();
                    ImGui.TextDisabled("配置中已存在此角色。");
                }
            }

            ImGuiExt.Separator();
        }

        if (characterConfig is not IpcCharacterConfig && characterConfig.HeelsConfig.Count > 0 && !characterConfig.HeelsConfig.Any(hc => hc.Enabled)) {
            ImGui.BeginGroup();
            ImGui.PushStyleColor(ImGuiCol.Text, ImGuiColors.DalamudOrange);
            ImGui.PushFont(UiBuilder.IconFont);
            ImGui.Text(FontAwesomeIcon.ExclamationTriangle.ToIconString());
            ImGui.PopFont();
            ImGui.SameLine();
            ImGui.TextWrapped("此角色下的所有偏移项当前都处于禁用状态。单击“启用”标题下的复选框开始使用高跟鞋偏移。");
            ImGui.PopStyleColor();
            ImGui.EndGroup();

            if (ImGui.IsItemHovered() && firstCheckboxScreenPosition is not { X : 0, Y : 0 }) {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                var dl = ImGui.GetForegroundDrawList();
                dl.AddLine(ImGui.GetMousePos(), firstCheckboxScreenPosition, ImGui.GetColorU32(ImGuiColors.DalamudOrange), 2);
            }
        }

        if (characterConfig is not IpcCharacterConfig && activeCharacter != null) {
            var customizePlusProfile = IPC.CustomizePlus.GetProfileOnCharacter(activeCharacter->ObjectIndex);
            if (customizePlusProfile != null) {
                if (customizePlusProfile.Bones.TryGetValue("n_root", out _)) {
                    ImGui.PushStyleColor(ImGuiCol.Button, ImGuiColors.DalamudRed * new Vector4(1, 1, 1, 0.3f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, ImGuiColors.DalamudRed * new Vector4(1, 1, 1, 0.3f));
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ImGuiColors.DalamudRed * new Vector4(1, 1, 1, 0.3f));
                    ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(0, 0));
                    ImGui.Button($"Customize Plus is modifying the root node of '{activeCharacter->NameString}'", new Vector2(ImGui.GetContentRegionAvail().X, 32 * ImGuiHelpers.GlobalScale));
                    ImGui.Button($"Simple Heels WILL NOT work for this character.", new Vector2(ImGui.GetContentRegionAvail().X, 32 * ImGuiHelpers.GlobalScale));
                    ImGui.PopStyleVar();
                    ImGui.PopStyleColor(3);
                }
            }
        }

        using (ImRaii.Disabled(characterConfig is IpcCharacterConfig)) {
            if (characterConfig is not (IpcCharacterConfig or GroupConfig) && ImGui.Checkbox($"为[{selectedName}]启用偏移。", ref characterConfig.Enabled)) {
                Plugin.RequestUpdateAll();
            }

            if (selectedCharacter is { Enabled: false }) {
                ImGui.SameLine();
                ImGui.TextColored(ImGuiColors.DalamudRed, "此配置已禁用。");
            }

            ImGuiExt.Separator();

            if (characterConfig is not IpcCharacterConfig && ImGui.CollapsingHeader("装备偏移", ImGuiTreeNodeFlags.DefaultOpen)) {
                var activeFootwear = GetModelIdForPlayer(activeCharacter, ModelSlot.Feet);
                var activeFootwearPath = GetModelPathForPlayer(activeCharacter, ModelSlot.Feet);

                var activeTop = GetModelIdForPlayer(activeCharacter, ModelSlot.Top);
                var activeTopPath = GetModelPathForPlayer(activeCharacter, ModelSlot.Top);

                var activeLegs = GetModelIdForPlayer(activeCharacter, ModelSlot.Legs);
                var activeLegsPath = GetModelPathForPlayer(activeCharacter, ModelSlot.Legs);

                var windowMax = ImGui.GetWindowPos() + ImGui.GetWindowSize();
                if (ImGui.BeginTable("OffsetsTable", 5, ImGuiTableFlags.Resizable)) {
                    ImGui.TableSetupColumn("启用", ImGuiTableColumnFlags.WidthFixed, checkboxSize * 4 + 3 * ImGuiHelpers.GlobalScale);
                    ImGui.TableSetupColumn("标签", ImGuiTableColumnFlags.WidthFixed, 120 * ImGuiHelpers.GlobalScale);
                    ImGui.TableSetupColumn("偏移", ImGuiTableColumnFlags.WidthFixed, (90 + (config.ShowPlusMinusButtons ? 50 : 0)) * ImGuiHelpers.GlobalScale);
                    ImGui.TableSetupColumn("服装", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, checkboxSize);

                    TableHeaderRow(TableHeaderAlign.Right, TableHeaderAlign.Center, TableHeaderAlign.Center, TableHeaderAlign.Left);
                    var deleteIndex = -1;
                    for (var i = 0; i < characterConfig.HeelsConfig.Count; i++) {
                        using var disableIfDrag = ImRaii.Disabled(beginDrag == i);
                        ImGui.PushID($"heels_{i}");
                        var heelConfig = characterConfig.HeelsConfig[i];
                        heelConfig.Label ??= string.Empty;
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();

                        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.One * ImGuiHelpers.GlobalScale);
                        ImGui.PushFont(UiBuilder.IconFont);

                        if (ImGui.Button($"{(char)(heelConfig.Locked ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen)}", new Vector2(checkboxSize))) {
                            if (heelConfig.Locked == false || ImGui.GetIO().KeyShift)
                                heelConfig.Locked = !heelConfig.Locked;
                        }

                        if (ImGui.IsItemHovered()) {
                            ImGui.PopFont();
                            if (heelConfig.Locked && ImGui.GetIO().KeyShift) {
                                ImGui.SetTooltip("解锁");
                            } else if (heelConfig.Locked) {
                                ImGui.SetTooltip("按住SHIFT键点击解锁");
                            } else {
                                ImGui.SetTooltip("锁定");
                            }

                            ImGui.PushFont(UiBuilder.IconFont);
                        }

                        if (beginDrag >= 0 && MouseWithin(ImGui.GetItemRectMin(), new Vector2(windowMax.X, ImGui.GetItemRectMax().Y))) {
                            endDrag = i;
                            endDragPosition = ImGui.GetItemRectMin();
                        }

                        ImGui.SameLine();

                        using (ImRaii.Disabled(beginDrag != i && heelConfig.Locked)) {
                            if (ImGui.Button($"{(char)FontAwesomeIcon.Trash}##delete", new Vector2(checkboxSize)) && ImGui.GetIO().KeyShift) {
                                deleteIndex = i;
                            }
                        }

                        if (ImGui.IsItemHovered() && !ImGui.GetIO().KeyShift) {
                            ImGui.PopFont();
                            ImGui.SetTooltip("按住SHIFT键点击删除。");
                            ImGui.PushFont(UiBuilder.IconFont);
                        }

                        ImGui.SameLine();
                        ImGui.Button($"{(char)FontAwesomeIcon.ArrowsUpDown}", new Vector2(checkboxSize));
                        if (beginDrag == -1 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && ImGui.IsMouseDown(ImGuiMouseButton.Left)) {
                            beginDrag = i;
                            endDrag = i;
                            endDragPosition = ImGui.GetItemRectMin();
                        }

                        ImGui.SameLine();
                        ImGui.PopFont();
                        ImGui.PopStyleVar();
                        if (ImGui.Checkbox("##enable", ref heelConfig.Enabled)) {
                            if (heelConfig.Enabled) {
                                foreach (var heel in characterConfig.GetDuplicates(heelConfig, true)) {
                                    heel.Enabled = false;
                                }

                                heelConfig.Enabled = true;
                            }
                        }

                        if (i == 0) {
                            firstCheckboxScreenPosition = ImGui.GetItemRectMin() + ImGui.GetItemRectSize() / 2;
                        }

                        if (ImGui.IsItemHovered()) {
                            ImGui.BeginTooltip();

                            if (heelConfig.Enabled) {
                                ImGui.Text("单击禁用此偏移。");
                            } else {
                                ImGui.Text("单击启用此偏移。");
                                var match = characterConfig.GetDuplicates(heelConfig, true).FirstOrDefault();
                                if (match != null) {
                                    if (!string.IsNullOrWhiteSpace(match.Label)) {
                                        ImGui.TextDisabled($"'{match.Label}' 将被禁用，因为使用了相同物品。");
                                    } else {
                                        ImGui.TextDisabled($"影响相同物品的偏移项将被禁用。");
                                    }
                                }
                            }

                            ImGui.EndTooltip();
                        }

                        using var disableIfLockedAndNotDragging = ImRaii.Disabled(beginDrag != i && heelConfig.Locked);

                        ImGui.TableNextColumn();
                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                        ImGui.InputText("##label", ref heelConfig.Label, 100);

                        ImGui.TableNextColumn();

                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                        if (ImGuiExt.FloatEditor("##offset", ref heelConfig.Offset, 0.001f, float.MinValue, float.MaxValue, "%.5f", resetValue: 0f)) {
                            if (heelConfig.Enabled) Plugin.RequestUpdateAll();
                        }

                        ImGui.TableNextColumn();

                        if (config.CopyAttributeButton) {
                            if (ImGuiComponents.IconButton(FontAwesomeIcon.Copy)) {
                                var valueStr = heelConfig.Offset.ToString(CultureInfo.InvariantCulture).Replace("-", "n_").Replace(".", "_").Replace("0", "a").Replace("1", "b").Replace("2", "c").Replace("3", "d").Replace("4", "e").Replace("5", "f").Replace("6", "g").Replace("7", "h").Replace("8", "i").Replace("9", "j");
                                ImGui.SetClipboardText($"heels_offset_{valueStr}");
                            }

                            if (ImGui.IsItemHovered()) {
                                var valueStr = heelConfig.Offset.ToString(CultureInfo.InvariantCulture).Replace("-", "n_").Replace(".", "_").Replace("0", "a").Replace("1", "b").Replace("2", "c").Replace("3", "d").Replace("4", "e").Replace("5", "f").Replace("6", "g").Replace("7", "h").Replace("8", "i").Replace("9", "j");
                                ImGui.SetTooltip($"复制属性偏移：\nheels_offset_{valueStr}");
                            }
                            
                            ImGui.SameLine();
                        }

                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);

                        var pathMode = heelConfig.PathMode;
                        var pathDisplay = heelConfig.Path ?? string.Empty;
                        if (pathMode) {
                            pathDisplay = pathDisplay.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                            if (!string.IsNullOrWhiteSpace(PenumbraModFolder) && !string.IsNullOrWhiteSpace(pathDisplay) && pathDisplay.StartsWith(PenumbraModFolder, StringComparison.InvariantCultureIgnoreCase)) {
                                pathDisplay = "[Penumbra] " + (heelConfig.Slot != ModelSlot.Feet ? $"[{heelConfig.Slot}] " : "") + pathDisplay.Remove(0, PenumbraModFolder.Length);
                            } else {
                                pathDisplay = (heelConfig.Slot != ModelSlot.Feet ? $"[{heelConfig.Slot}] " : "") + pathDisplay;
                            }
                        }

                        if (ImGui.BeginCombo("##footwear", pathMode ? pathDisplay : GetModelName(heelConfig.ModelId, heelConfig.Slot), ImGuiComboFlags.HeightLargest)) {
                            if (ImGui.BeginTabBar("##footwear_tabs")) {
                                if (pathMode) {
                                    if (ImGui.TabItemButton("模型ID")) {
                                        heelConfig.PathMode = false;
                                        (heelConfig.Slot, heelConfig.RevertSlot) = (heelConfig.RevertSlot, heelConfig.Slot);
                                    }
                                }

                                if (ImGui.BeginTabItem((pathMode ? "模型路径" : "模型ID") + "###currentConfigType")) {
                                    if (pathMode) {
                                        heelConfig.Path ??= string.Empty;
                                        ImGui.TextWrapped("根据模型的文件路径分配偏移值，可以是游戏路径或半影(Penumbra)的模型路径。");
                                        ImGui.TextDisabled("文件路径：");
                                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                                        ImGui.InputText("##pathInput", ref heelConfig.Path, 1024);

                                        ImGui.TextDisabled("装备位置：");
                                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                                        if (ImGui.BeginCombo("##slotInput", $"{heelConfig.Slot}")) {
                                            if (ImGui.Selectable($"{ModelSlot.Top}", heelConfig.Slot == ModelSlot.Top)) heelConfig.Slot = ModelSlot.Top;
                                            if (ImGui.Selectable($"{ModelSlot.Legs}", heelConfig.Slot == ModelSlot.Legs)) heelConfig.Slot = ModelSlot.Legs;
                                            if (ImGui.Selectable($"{ModelSlot.Feet}", heelConfig.Slot == ModelSlot.Feet)) heelConfig.Slot = ModelSlot.Feet;
                                            ImGui.EndCombo();
                                        }

                                        var activeSlotPath = heelConfig.Slot switch {
                                            ModelSlot.Top => activeTopPath,
                                            ModelSlot.Legs => activeLegsPath,
                                            _ => activeFootwearPath
                                        };

                                        if (activeSlotPath != null) {
                                            if (ImGui.Button("当前模型路径")) {
                                                heelConfig.Path = activeSlotPath;
                                            }

                                            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) {
                                                ImGui.SetTooltip(activeSlotPath);
                                            }
                                        }
                                    } else {
                                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                                        if (ImGui.IsWindowAppearing()) {
                                            footwearSearch = string.Empty;
                                            ImGui.SetKeyboardFocusHere();
                                        }

                                        ImGui.InputTextWithHint("##footwearSearch", "搜索...", ref footwearSearch, 100);

                                        if (ImGui.BeginChild("##footwearSelectScroll", new Vector2(-1, 200))) {
                                            foreach (var shoeModel in shoeModelList.Value.Values) {
                                                if (!string.IsNullOrWhiteSpace(footwearSearch)) {
                                                    if (!((ushort.TryParse(footwearSearch, out var searchId) && searchId == shoeModel.Id) || (shoeModel.Name ?? $"Unknown#{shoeModel.Id}").Contains(footwearSearch, StringComparison.InvariantCultureIgnoreCase) || shoeModel.Items.Any(shoeItem => shoeItem.Name.ToDalamudString().TextValue.Contains(footwearSearch, StringComparison.InvariantCultureIgnoreCase)))) {
                                                        continue;
                                                    }
                                                }

                                                if (ImGui.Selectable($"{shoeModel.Name}##shoeModel_{shoeModel.Id}")) {
                                                    heelConfig.ModelId = shoeModel.Id;
                                                    heelConfig.Slot = shoeModel.Slot;
                                                    ImGui.CloseCurrentPopup();
                                                }

                                                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && shoeModel.Items.Count > 3) {
                                                    ShowModelTooltip(shoeModel.Id, shoeModel.Slot);
                                                }
                                            }
                                        }

                                        ImGui.EndChild();
                                    }

                                    ImGui.EndTabItem();
                                }

                                if (!pathMode) {
                                    if (ImGui.TabItemButton("模型路径")) {
                                        heelConfig.PathMode = true;
                                        (heelConfig.Slot, heelConfig.RevertSlot) = (heelConfig.RevertSlot, heelConfig.Slot);
                                    }
                                }

                                ImGui.EndTabBar();
                            }

                            ImGui.EndCombo();
                        }

                        ImGui.TableNextColumn();

                        if ((heelConfig.Slot == ModelSlot.Feet && ((heelConfig.PathMode == false && activeFootwear == heelConfig.ModelId) || (heelConfig.PathMode && activeFootwearPath != null && activeFootwearPath.Equals(heelConfig.Path, StringComparison.OrdinalIgnoreCase)))) || (heelConfig.Slot == ModelSlot.Legs && ((heelConfig.PathMode == false && activeLegs == heelConfig.ModelId) || (heelConfig.PathMode && activeLegsPath != null && activeLegsPath.Equals(heelConfig.Path, StringComparison.OrdinalIgnoreCase)))) || (heelConfig.Slot == ModelSlot.Top && ((heelConfig.PathMode == false && activeTop == heelConfig.ModelId) || (heelConfig.PathMode && activeTopPath != null && activeTopPath.Equals(heelConfig.Path, StringComparison.OrdinalIgnoreCase))))) {
                            ShowActiveOffsetMarker(activeCharacterAsCharacter != null, heelConfig.Enabled, activeHeelConfig?.Is(heelConfig) ?? false, "当前穿戴");
                            if (heelConfig.Enabled) {
                                wearingMatchCount++;
                                usingDefault = false;
                            }
                        }

                        ImGui.PopID();
                    }

                    if (deleteIndex >= 0) {
                        characterConfig.HeelsConfig.RemoveAt(deleteIndex);
                    }

                    ImGui.EndTable();

                    if (wearingMatchCount > 1) {
                        ImGui.BeginGroup();
                        ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled));
                        ImGui.PushFont(UiBuilder.IconFont);
                        ImGui.Text(FontAwesomeIcon.InfoCircle.ToIconString());
                        ImGui.PopFont();
                        ImGui.SameLine();
                        ImGui.TextWrapped("你佩戴的装备匹配到多个已启用的偏移项。");
                        ImGui.PopStyleColor();
                        ImGui.EndGroup();
                        if (ImGui.IsItemHovered()) {
                            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                            ImGui.BeginTooltip();
                            ImGui.Text("偏移值将按以下优先级生效：");
                            ImGui.Text(" - 首先启用你佩戴的'[身体装备]'偏移值。");
                            ImGui.Text(" - 然后启用你佩戴的'[腿部装备]'偏移值。");
                            ImGui.Text(" - 最后启用你佩戴的'[脚部装备]'偏移值。");
                            ImGui.EndTooltip();
                        }
                    }

                    if (beginDrag >= 0) {
                        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) {
                            if (endDrag != beginDrag) {
                                var move = characterConfig.HeelsConfig[beginDrag];
                                characterConfig.HeelsConfig.RemoveAt(beginDrag);
                                characterConfig.HeelsConfig.Insert(endDrag, move);
                            }

                            beginDrag = -1;
                            endDrag = -1;
                        } else {
                            var dl = ImGui.GetWindowDrawList();
                            dl.AddLine(endDragPosition, endDragPosition + new Vector2(ImGui.GetWindowContentRegionMax().X, 0), ImGui.GetColorU32(ImGuiCol.DragDropTarget), 2 * ImGuiHelpers.GlobalScale);
                        }
                    }

                    bool ShowAddButton(ushort id, ModelSlot slot) {
                        if (shoeModelList.Value.ContainsKey((id, slot))) {
                            if (ImGui.Button($"为[{GetModelName(id, slot)}]添加一条偏移设置")) {
                                characterConfig.HeelsConfig.Add(new HeelConfig() { ModelId = id, Slot = slot, Enabled = !characterConfig.HeelsConfig.Any(h => h is { PathMode: false } && h.ModelId == id) });
                            }

                            return true;
                        }

                        return false;
                    }

                    void ShowAddPathButton(string? path, ModelSlot slot) {
                        var pathDisplay = path ?? string.Empty;

                        pathDisplay = pathDisplay.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                        if (!string.IsNullOrWhiteSpace(PenumbraModFolder) && !string.IsNullOrWhiteSpace(pathDisplay) && pathDisplay.StartsWith(PenumbraModFolder, StringComparison.InvariantCultureIgnoreCase)) {
                            pathDisplay = "[Penumbra] " + (slot != ModelSlot.Feet ? $"[{slot}] " : "") + pathDisplay.Remove(0, PenumbraModFolder.Length);
                        } else {
                            pathDisplay = (slot != ModelSlot.Feet ? $"[{slot}] " : "") + pathDisplay;
                        }

                        if (ImGui.Button($"添加路径：{pathDisplay}")) {
                            characterConfig.HeelsConfig.Add(new HeelConfig() { PathMode = true, Path = path, Slot = slot, Enabled = !characterConfig.HeelsConfig.Any(h => h is { PathMode: true } && string.Equals(h.Path, path, StringComparison.OrdinalIgnoreCase)) });
                        }

                        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) {
                            ImGui.SetTooltip($"{path}");
                        }
                    }

                    if (characterConfig is not IpcCharacterConfig) {
                        if (ImGui.GetIO().KeyShift != config.PreferModelPath && (ImGui.GetIO().KeyCtrl ? activeLegsPath : ImGui.GetIO().KeyAlt ? activeTopPath : activeFootwearPath) != null) {
                            ShowAddPathButton(ImGui.GetIO().KeyCtrl ? activeLegsPath : ImGui.GetIO().KeyAlt ? activeTopPath : activeFootwearPath, ImGui.GetIO().KeyCtrl ? ModelSlot.Legs : ImGui.GetIO().KeyAlt ? ModelSlot.Top : ModelSlot.Feet);
                        } else {
                            if (!(ShowAddButton(activeTop, ModelSlot.Top) || ShowAddButton(activeLegs, ModelSlot.Legs) || ShowAddButton(activeFootwear, ModelSlot.Feet))) {
                                if (ImGui.Button($"添加一条新的偏移设置")) {
                                    characterConfig.HeelsConfig.Add(new HeelConfig() { ModelId = 0, Slot = ModelSlot.Feet, Enabled = !characterConfig.HeelsConfig.Any(h => h is { PathMode: false, ModelId: 0 }) });
                                }
                            }
                        }
                    }
                }
            }

            ImGuiExt.Separator();
            var tableDl = ImGui.GetWindowDrawList();
            var w = ImGui.GetContentRegionAvail().X;

            var emoteOffsetsOpen = true;

            if (characterConfig is IpcCharacterConfig) {
                ImGui.CollapsingHeader("情感动作偏移##ipcCharacterConfig", ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.Leaf);
            } else {
                emoteOffsetsOpen = ImGui.CollapsingHeader("情感动作偏移", ImGuiTreeNodeFlags.DefaultOpen);
            }

            if (emoteOffsetsOpen && characterConfig.EmoteConfigs != null) {
                var space = ImGui.GetContentRegionAvail().X;
                if (ImGui.BeginTable("emoteOffsets", (characterConfig is IpcCharacterConfig ? 7 : 9) - (space < 1000 ? 3 : 0), ImGuiTableFlags.NoClip | (space < 1000 ? ImGuiTableFlags.None : ImGuiTableFlags.Resizable))) {
                    
                    if (characterConfig is not IpcCharacterConfig) {
                        ImGui.TableSetupColumn("启用", ImGuiTableColumnFlags.WidthFixed, checkboxSize * 4 + 3 * ImGuiHelpers.GlobalScale);
                        ImGui.TableSetupColumn("标签", ImGuiTableColumnFlags.WidthStretch, 0.15f);
                    }
                    ImGui.TableSetupColumn("情感动作", ImGuiTableColumnFlags.WidthStretch, 0.3f);
                    ImGui.TableSetupColumn("相对", ImGuiTableColumnFlags.WidthFixed, checkboxSize);
                    if (space >= 1000) {
                        ImGui.TableSetupColumn("高度偏移", ImGuiTableColumnFlags.WidthStretch, 0.1625f);
                        ImGui.TableSetupColumn("前后偏移", ImGuiTableColumnFlags.WidthStretch, 0.1625f);
                        ImGui.TableSetupColumn("左右偏移", ImGuiTableColumnFlags.WidthStretch, 0.1625f);
                        ImGui.TableSetupColumn("    旋转", ImGuiTableColumnFlags.WidthStretch, 0.1625f);
                    } else {
                        ImGui.TableSetupColumn("偏移", ImGuiTableColumnFlags.WidthStretch, 0.65f);
                    }
                    
                    ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, checkboxSize);

                    if (characterConfig is IpcCharacterConfig) {
                        TableHeaderRow(TableHeaderAlign.Left, TableHeaderAlign.Center, TableHeaderAlign.Center, TableHeaderAlign.Center, TableHeaderAlign.Center, TableHeaderAlign.Center, TableHeaderAlign.Left);
                    } else {
                        TableHeaderRow(TableHeaderAlign.Right, TableHeaderAlign.Center, TableHeaderAlign.Center, TableHeaderAlign.Left, TableHeaderAlign.Center, TableHeaderAlign.Center, TableHeaderAlign.Center, TableHeaderAlign.Center, TableHeaderAlign.Left);
                    }

                    var i = 0;
                    EmoteConfig? deleteEmoteConfig = null;

                    for (var emoteIndex = 0; emoteIndex < characterConfig.EmoteConfigs.Count; emoteIndex++) {
                        var e = characterConfig.EmoteConfigs[emoteIndex];
                        using var _ = ImRaii.PushId($"emoteConfig_{i++}");
                        ImGui.TableNextRow();

                        if (characterConfig is not IpcCharacterConfig) {
                            ImGui.TableNextColumn();
                            if (i != 0) {
                                var s = ImGui.GetStyle().ItemSpacing.Y / 2;
                                tableDl.AddLine(ImGui.GetCursorScreenPos() - new Vector2(0, s), ImGui.GetCursorScreenPos() + new Vector2(w, -s), ImGui.GetColorU32(ImGuiCol.Separator) & 0x20FFFFFF);
                            }

                            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(1))) {
                                using (ImRaii.Disabled(e.Locked || !ImGui.GetIO().KeyShift))
                                using (ImRaii.PushFont(UiBuilder.IconFont)) {
                                    if (ImGui.Button(FontAwesomeIcon.Eraser.ToIconString(), new Vector2(checkboxSize))) {
                                        e.Offset = new Vector3(0, 0, 0);
                                        e.Rotation = 0;
                                    }
                                }
                                
                                if (e.Locked == false && !ImGui.GetIO().KeyShift && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) {
                                    ImGui.SetTooltip("按住SHIFT重置所有值为零。");
                                }
                                
                                ImGui.SameLine();
                                using (ImRaii.Disabled(e.Locked || !ImGui.GetIO().KeyShift))
                                using (ImRaii.PushFont(UiBuilder.IconFont)) {
                                    if (ImGui.Button(FontAwesomeIcon.Trash.ToIconString(), new Vector2(checkboxSize))) {
                                        deleteEmoteConfig = e;
                                    }
                                }

                                if (e.Locked == false && !ImGui.GetIO().KeyShift && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) {
                                    ImGui.SetTooltip("按住SHIFT键点击删除。");
                                }

                                ImGui.SameLine();
                                using (ImRaii.PushColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ButtonActive), e.Editing))
                                using (ImRaii.PushFont(UiBuilder.IconFont)) {
                                    if (ImGui.Button(FontAwesomeIcon.Edit.ToIconString(), new Vector2(checkboxSize))) {
                                        e.Editing = !e.Editing;
                                    }
                                }

                                ImGui.SameLine();
                                ImGui.Checkbox("##enable", ref e.Enabled);
                            }

                            ImGui.TableNextColumn();
                            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                            ImGui.InputText("##label", ref e.Label, 100);
                        }

                        ImGui.TableNextColumn();
                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);

                        var previewEmoteName = characterConfig is not IpcCharacterConfig && e is { Editing: false, LinkedEmotes.Count: > 0 } ? $"{e.Emote.Name} (+ {e.LinkedEmotes.Count} other{(e.LinkedEmotes.Count > 1 ? "s" : "")})" : e.Emote.Name;

                        ImGuiExt.IconTextFrame(e.Emote.Icon, previewEmoteName);
                        ImGui.TableNextColumn();
                        ImGui.Checkbox("##relativeOffset", ref e.RelativeOffset);
                        
                        if (space >= 1000) {
                            ImGui.TableNextColumn();
                            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                            ImGuiExt.FloatEditor("##height", ref e.Offset.Y, 0.0001f, allowPlusMinus: characterConfig is not IpcCharacterConfig, resetValue: 0f);
                            ImGui.TableNextColumn();
                            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                            ImGuiExt.FloatEditor("##forward", ref e.Offset.Z, 0.0001f, allowPlusMinus: characterConfig is not IpcCharacterConfig, resetValue: 0f);
                            ImGui.TableNextColumn();
                            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                            ImGuiExt.FloatEditor("##side", ref e.Offset.X, 0.0001f, allowPlusMinus: characterConfig is not IpcCharacterConfig, resetValue: 0f);
                            ImGui.TableNextColumn();
                            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                            var rot = e.Rotation * 180f / MathF.PI;

                            if (ImGuiExt.FloatEditor("##rotation", ref rot, format: "%.0f", allowPlusMinus: characterConfig is not IpcCharacterConfig, customPlusMinus: 1, resetValue: 0f)) {
                                if (rot < 0) rot += 360;
                                if (rot >= 360) rot -= 360;
                                e.Rotation = rot * MathF.PI / 180f;
                            }
                        } else {
                            ImGui.TableNextColumn();

                            using (ImRaii.ItemWidth(ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize("  旋转  ").X)) {
                                ImGuiExt.FloatEditor("高度", ref e.Offset.Y, 0.0001f, allowPlusMinus: characterConfig is not IpcCharacterConfig, resetValue: 0f);
                                ImGuiExt.FloatEditor("前后", ref e.Offset.Z, 0.0001f, allowPlusMinus: characterConfig is not IpcCharacterConfig, resetValue: 0f);
                                ImGuiExt.FloatEditor("两侧", ref e.Offset.X, 0.0001f, allowPlusMinus: characterConfig is not IpcCharacterConfig, resetValue: 0f);
                                var rot = e.Rotation * 180f / MathF.PI;
                                if (ImGuiExt.FloatEditor("旋转", ref rot, format: "%.0f", allowPlusMinus: characterConfig is not IpcCharacterConfig, customPlusMinus: 1, resetValue: 0f)) {
                                    if (rot < 0) rot += 360;
                                    if (rot >= 360) rot -= 360;
                                    e.Rotation = rot * MathF.PI / 180f;
                                }
                            }
                        }

                        ImGui.TableNextColumn();

                        var activeEmote = EmoteIdentifier.Get(activeCharacterAsCharacter);
                        
                        ShowActiveOffsetMarker(activeCharacterAsCharacter != null && activeEmote != null && (activeEmote == e.Emote || (characterConfig is not IpcCharacterConfig && e.Editing == false && e.LinkedEmotes.Contains(activeEmote))), e.Enabled, activeHeelConfig?.Is(e) ?? false, "当前正在执行情感动作。");

                        if (characterConfig is IpcCharacterConfig || e.Editing) {
                            var fl = characterConfig is not IpcCharacterConfig;
                            foreach (var linked in e.LinkedEmotes.ToArray()) {
                                using var __ = ImRaii.PushId($"linkedEmote_{i++}");
                                ImGui.TableNextRow();

                                if (characterConfig is not IpcCharacterConfig) {
                                    ImGui.TableNextColumn();
                                    ImGui.TableNextColumn();
                                    using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(1))) {
                                        using (ImRaii.PushFont(UiBuilder.IconFont)) {
                                            ImGui.Text($"{(char)FontAwesomeIcon.ArrowUpLong}");
                                        }

                                        var paddingSize = (ImGui.GetContentRegionAvail().X - ImGui.GetItemRectSize().X * 2 - ImGui.GetFrameHeight() * 2 - 4) / 2f;
                                        ImGui.SameLine();
                                        ImGui.Dummy(new Vector2(paddingSize, 1));
                                        ImGui.SameLine();

                                        if (ImGuiExt.IconButton(FontAwesomeIcon.Unlink, null, ImGui.GetIO().KeyShift, "取消链接情感动作", "按住SHIFT")) {
                                            e.LinkedEmotes.Remove(linked);
                                            characterConfig.EmoteConfigs.Insert(emoteIndex + 1, new EmoteConfig() { Enabled = e.Enabled, Emote = linked, Offset = new Vector3(e.Offset.X, e.Offset.Y, e.Offset.Z), Rotation = e.Rotation });
                                        }

                                        ImGui.SameLine();

                                        if (ImGuiExt.IconButton(FontAwesomeIcon.Trash, null, ImGui.GetIO().KeyShift, "删除链接的情感动作", "按住SHIFT")) {
                                            e.LinkedEmotes.Remove(linked);
                                        }

                                        ImGui.SameLine();
                                        ImGui.Dummy(new Vector2(paddingSize, 1));
                                        ImGui.SameLine();

                                        using (ImRaii.PushFont(UiBuilder.IconFont)) {
                                            ImGui.Text($"{(char)FontAwesomeIcon.ArrowUpLong}");
                                        }
                                    }
                                }

                                ImGui.TableNextColumn();

                                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                                ImGuiExt.IconTextFrame(linked.Icon, linked.Name);
                                ImGui.TableNextColumn();
                                using (ImRaii.PushFont(UiBuilder.IconFont)) {
                                    ImGui.Text($"{(char)FontAwesomeIcon.ArrowUpLong}");
                                }

                                if (fl) {
                                    fl = false;
                                    ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFont().FontSize, ImGui.GetItemRectMin() + new Vector2(ImGui.GetContentRegionAvail().X + ImGui.GetItemRectSize().X, 0), ImGui.GetColorU32(ImGuiCol.TextDisabled), "链接的情感动作使用与其基础相同的偏移量。");
                                }

                                if (space >= 1000) {
                                    ImGui.TableNextColumn();
                                    ImGui.TableNextColumn();
                                    ImGui.TableNextColumn();
                                }
                                
                                ImGui.TableNextColumn();

                                
                                
                                ShowActiveOffsetMarker(activeCharacterAsCharacter != null && activeEmote == linked, e.Enabled, activeHeelConfig?.Is(e) ?? false, "情感动作当前正在执行");
                            }

                            if (characterConfig is not IpcCharacterConfig) {
                                ImGui.TableNextRow();
                                ImGui.TableNextColumn();
                                ImGui.TableNextColumn();
                                ImGui.TableNextColumn();

                                using (ImRaii.Disabled(activeCharacterAsCharacter == null || activeEmote == null || e.Emote == activeEmote || e.LinkedEmotes.Contains(activeEmote)))
                                using (ImRaii.PushFont(UiBuilder.IconFont)) {
                                    if (ImGui.Button(FontAwesomeIcon.PersonDressBurst.ToIconString(), new Vector2(checkboxSize))) {
                                        if (activeEmote != null) {
                                            e.LinkedEmotes.Add(activeEmote);
                                        }
                                    }
                                }

                                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && activeCharacterAsCharacter != null) {
                                    if (activeEmote == null) {
                                        ImGui.SetTooltip($"链接激活的情感动作");
                                    } else {
                                        ImGui.SetTooltip($"链接激活的情感动作：\n{activeEmote.Name}");
                                    }
                                    
                                }

                                ImGui.SameLine();

                                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                                if (ImGui.BeginCombo("##addLinkedEmote", "链接情感动作...", ImGuiComboFlags.HeightLargest)) {
                                    if (ImGui.IsWindowAppearing()) {
                                        searchInput = string.Empty;
                                        ImGui.SetKeyboardFocusHere();
                                    }

                                    ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                                    ImGui.InputTextWithHint("##searchInput", "搜索...", ref searchInput, 128);

                                    if (ImGui.BeginChild("##searchScroll", new Vector2(ImGui.GetContentRegionAvail().X, 300))) {
                                        
                                        using (ImRaii.PushColor(ImGuiCol.FrameBgHovered, ImGui.GetColorU32(ImGuiCol.ButtonHovered))) {
                                            foreach (var emote in EmoteIdentifier.List) {
                                                if (!string.IsNullOrWhiteSpace(searchInput)) {
                                                    if (!(emote.Name.Contains(searchInput, StringComparison.InvariantCultureIgnoreCase) || (ushort.TryParse(searchInput, out var searchShort) && searchShort == emote.EmoteModeId))) continue;
                                                }

                                                if (emote == e.Emote || e.LinkedEmotes.Contains(emote)) continue;
                                                // if (emote.Icon == 0) continue;
                                                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                                                if (ImGuiExt.IconTextFrame(emote.Icon, emote.Name, true)) {
                                                    e.LinkedEmotes.Add(emote);
                                                }
                                            }
                                        }
                                        
                                    }

                                    ImGui.EndChild();

                                    ImGui.EndCombo();
                                }
                            }
                        }
                    }

                    if (deleteEmoteConfig != null) {
                        characterConfig.EmoteConfigs.Remove(deleteEmoteConfig);
                    }

                    ImGui.EndTable();
                }

                if (characterConfig is not IpcCharacterConfig) {
                    var currentEmote = EmoteIdentifier.Get(activeCharacterAsCharacter);
                    using (ImRaii.Disabled(currentEmote == null))
                    using (ImRaii.PushFont(UiBuilder.IconFont)) {
                        if (ImGui.Button(FontAwesomeIcon.PersonDressBurst.ToIconString(), new Vector2(checkboxSize))) {
                            if (currentEmote != null) {
                                characterConfig.EmoteConfigs.Add(new EmoteConfig() { Emote = currentEmote, Enabled = characterConfig.EmoteConfigs.All(ec => ec.Enabled == false || ec.Emote != currentEmote) });
                            }
                        }
                    }

                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && activeCharacterAsCharacter != null) {
                        if (currentEmote == null) {
                            ImGui.SetTooltip($"添加当前情感动作");
                        } else {
                            ImGui.SetTooltip($"添加当前情感动作：\n{currentEmote.Name}");
                        }
                    }

                    ImGui.SameLine();
                    ImGui.SetNextItemWidth(250 * ImGuiHelpers.GlobalScale);
                    if (ImGui.BeginCombo("##addCurrentEmote", "添加情感动作...", ImGuiComboFlags.HeightLargest)) {
                        if (ImGui.IsWindowAppearing()) {
                            searchInput = string.Empty;
                            ImGui.SetKeyboardFocusHere();
                        }

                        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                        ImGui.InputTextWithHint("##searchInput", "搜索...", ref searchInput, 128);
                        if (ImGui.BeginChild("##searchScroll", new Vector2(ImGui.GetContentRegionAvail().X, 300))) {
                            using (ImRaii.PushColor(ImGuiCol.FrameBgHovered, ImGui.GetColorU32(ImGuiCol.ButtonHovered))) {
                                foreach (var emote in EmoteIdentifier.List) {
                                    if (!string.IsNullOrWhiteSpace(searchInput)) {
                                        if (!(emote.Name.Contains(searchInput, StringComparison.InvariantCultureIgnoreCase) || (ushort.TryParse(searchInput, out var searchShort) && searchShort == emote.EmoteModeId))) continue;
                                    }
                                    
                                    ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
                                    if (ImGuiExt.IconTextFrame(emote.Icon, emote.Name, true)) {
                                        characterConfig.EmoteConfigs.Add(new EmoteConfig() { Emote = emote, Enabled = characterConfig.EmoteConfigs.All(ec => ec.Enabled == false || ec.Emote != emote) });
                                    }
                                }
                            }
                        }

                        ImGui.EndChild();
                        ImGui.EndCombo();
                    }
                }
            }

            ImGuiExt.Separator();
            ImGuiExt.FloatEditor("默认偏移", ref characterConfig.DefaultOffset, 0.001f, allowPlusMinus: characterConfig is not IpcCharacterConfig, resetValue: 0f);
            ImGui.SameLine();
            ImGuiComponents.HelpMarker("默认偏移将用于所有尚未配置的鞋类。");
            ImGui.SameLine();
            ShowActiveOffsetMarker(activeCharacterAsCharacter != null && usingDefault, true, activeHeelConfig?.Is(characterConfig) ?? false, "默认偏移处于激活状态");
        }

        if (Plugin.Config.ShowSpecialOptions && ImGui.CollapsingHeader("Special Options")) {
            ImGui.TextDisabled("These options have little to nothing to do with heels. I just like them.");

            var activeVoiceId = activeCharacterAsCharacter != null ? (ushort?) activeCharacterAsCharacter->Vfx.VoiceId : null;
            
            if (ImGui.BeginCombo("Custom Voice", characterConfig.CustomVoiceId == null ? $"[Default] Voice#{activeVoiceId}" : $"Voice#{characterConfig.CustomVoiceId.Value}", ImGuiComboFlags.HeightLargest)) {

                if (ImGui.IsWindowAppearing() && voicePickerRace == 0) {
                    voicePickerRace = activeCharacterAsCharacter->DrawData.CustomizeData.Race;
                    voicePickerTribe = activeCharacterAsCharacter->DrawData.CustomizeData.Tribe;
                    voicePickerFemale = activeCharacterAsCharacter->DrawData.CustomizeData.Sex == 1;
                }
                
                
                VoicePicker(ref characterConfig.CustomVoiceId, activeVoiceId);
                
                ImGui.EndCombo();
            }
        }
        if (Plugin.IsDebug && activeCharacter != null) {
            if (ImGui.TreeNode("Debug Information")) {
                if (ImGui.TreeNode("激活偏移")) {
                    if (activeHeelConfig == null) {
                        ImGui.TextDisabled("无激活的偏移");
                    } else if (activeHeelConfig is CharacterConfig cc) {
                        ImGui.Text($"使用默认偏移：{cc.DefaultOffset}");
                    } else {
                        Util.ShowStruct(activeHeelConfig, 0);
                    }
                    ImGui.TreePop();
                }
                
                if (ImGui.TreeNode("情感动作")) {
                    var emoteId = EmoteIdentifier.Get(activeCharacterAsCharacter);
                    if (emoteId == null) {
                        ImGui.TextDisabled("无");
                    } else {
                        Util.ShowObject(emoteId);
                    }
                    
                    ImGui.TreePop();
                }
                ImGui.TreePop();
            }
        }

        if (Plugin.IsDebug) {
            if (characterConfig is IpcCharacterConfig ipcCharacter && ImGui.TreeNode("IPC Data")) {
                if (ipcCharacter.EmotePosition != null && activeCharacterAsCharacter->Mode is CharacterModes.EmoteLoop or CharacterModes.InPositionLoop) {
                    ImGui.Text("Position Error:");
                    var pos = (Vector3) activeCharacter->Position;
                    var emotePos = ipcCharacter.EmotePosition.GetOffset();

                    var eR = 180f / MathF.PI * ipcCharacter.EmotePosition.R;
                    var cR = 180f / MathF.PI * activeCharacter->Rotation;
                    
                    var rotDif = 180 - MathF.Abs(MathF.Abs(eR - cR) - 180);
                    ImGui.Indent();
                    ImGui.Text($"Position: {Vector3.Distance(pos, emotePos)}");
                    ImGui.Text($"Rotation: {rotDif}");
                    if (ImGui.GetIO().KeyShift) {
                        if (PluginService.GameGui.WorldToScreen(pos, out var a)) {
                            var dl = ImGui.GetBackgroundDrawList(ImGuiHelpers.MainViewport);
                            dl.AddCircleFilled(a, 3, 0xFF0000FF);
                        }

                        if (PluginService.GameGui.WorldToScreen(emotePos, out var b)) {
                            var dl = ImGui.GetBackgroundDrawList(ImGuiHelpers.MainViewport);
                            dl.AddCircle(b, 3, 0xFF00FF00);
                        }
                    }
                    
                    ImGui.Unindent();
                }

                ipcDataViewer.Draw("Data", ipcCharacter.IpcJson);

                ImGui.TreePop();
            }
        }
    }


    private bool voicePickerFemale;
    private uint voicePickerRace;
    private uint voicePickerTribe;
    

    private bool VoicePicker(ref ushort? voiceId, ushort? activeVoiceId) {
        var ret = false;
        if (ImGui.Selectable("使用默认语音", voiceId == null)) {
            voiceId = null;
            ret = true;
        }
        
        
        
        var activeTabName = voicePickerFemale ? "女性" : "男性";
        if (ImGui.BeginTabBar("voicePickerSex")) {
            using (ImRaii.PushColor(ImGuiCol.Tab, ImGui.GetColorU32(ImGuiCol.TabActive), !voicePickerFemale)) {
                if (ImGui.TabItemButton("男性")) voicePickerFemale = false;
            }
            using (ImRaii.PushColor(ImGuiCol.Tab, ImGui.GetColorU32(ImGuiCol.TabActive), voicePickerFemale)) {
                if (ImGui.TabItemButton("女性")) voicePickerFemale = true;
            }
            
            ImGui.EndTabBar();
        }
        
        if (ImGui.BeginTabBar("voicePickerRaceTribe")) {
            foreach (var r in PluginService.Data.GetExcelSheet<Race>()) {
                if (r.RowId == 0) continue;
                if (r.RowId == 1) {
                    // Split Hyur

                    foreach (var t in PluginService.Data.GetExcelSheet<Tribe>().Where(t => t.RowId == r.RowId * 2 || t.RowId == t.RowId * 2 - 1)) {
                        using (ImRaii.PushColor(ImGuiCol.Tab, ImGui.GetColorU32(ImGuiCol.TabActive), voicePickerTribe == t.RowId && voicePickerRace == r.RowId)) {
                            if (ImGui.TabItemButton((voicePickerFemale ? t.Feminine : t.Masculine).ExtractText())) {
                                voicePickerTribe = t.RowId;
                                voicePickerRace = r.RowId;
                            }

                            if (voicePickerRace == r.RowId && voicePickerTribe == t.RowId) {
                                activeTabName = $"{(voicePickerFemale ? "女性" : "男性")} {(voicePickerFemale ? t.Feminine : t.Masculine).ExtractText()}";
                            }
                            
                        }
                    }
                    
                } else {
                    using (ImRaii.PushColor(ImGuiCol.Tab, ImGui.GetColorU32(ImGuiCol.TabActive), voicePickerRace == r.RowId)) {
                        if (ImGui.TabItemButton((voicePickerFemale ? r.Feminine : r.Masculine).ExtractText())) {
                            voicePickerTribe = r.RowId * 2 - 1;
                            voicePickerRace = r.RowId;
                        }
                        
                        if (voicePickerRace == r.RowId) {
                            activeTabName = $"{(voicePickerFemale ? "女性" : "男性")} {(voicePickerFemale ? r.Feminine : r.Masculine).ExtractText()}";
                        }
                    }
                }
            }
            
            ImGui.EndTabBar();
        }

        if (!PluginService.Data.GetExcelSheet<CharaMakeType>().TryGetFirst(cmt => cmt.Race.RowId == voicePickerRace && cmt.Tribe.RowId == voicePickerTribe && cmt.Gender == (voicePickerFemale ? 1 : 0), out var charaMakeType))
            return ret;
        
        for (var i = 0; i < charaMakeType.VoiceStruct.Count; i++) {
            var voice = charaMakeType.VoiceStruct[i];
            if (ImGui.Selectable($"{activeTabName} Voice#{i+1}", voice == voiceId || voiceId == null && activeVoiceId == voice)) {
                voiceId = voice;
                ret = true;
            }

            if (!ImGui.IsItemHovered()) continue;
            var otherMatches = PluginService.Data.GetExcelSheet<CharaMakeType>().Where(cmt => cmt.VoiceStruct.Contains(voice)).Select(cmt => $"{(cmt.Gender == 1 ? "女性" : "男性")} {(cmt.Race.RowId == 1 ? (cmt.Gender == 1 ? cmt.Tribe.Value.Feminine : cmt.Tribe.Value.Masculine).ExtractText() : (cmt.Gender == 1 ? cmt.Race.Value.Feminine : cmt.Race.Value.Masculine).ExtractText())} Voice#{cmt.VoiceStruct.IndexOf(voice)+1}").Distinct().Where(str => !str.StartsWith(activeTabName)).ToList();

            if (otherMatches.Count <= 0) continue;
            using (ImRaii.Tooltip()) {
                        
                ImGui.Text("相同的语音：");
                using (ImRaii.PushIndent()) {
                    foreach (var m in otherMatches) {
                        ImGui.Text($"{m}");
                    }
                }
            }
        }
        

        return ret;
    }
    

    private SimpleJsonViewer ipcDataViewer = new SimpleJsonViewer();
    private void ShowActiveOffsetMarker(bool show, bool isEnabled, bool isActive, string tooltipText) {
        if (!show) {
            using (ImRaii.PushFont(UiBuilder.IconFont)) 
                ImGui.Dummy(ImGui.CalcTextSize(FontAwesomeIcon.ArrowLeft.ToIconString()));
            return;
        }
        
        using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.HealerGreen, isEnabled && isActive))
        using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudViolet, isEnabled && isActive == false))
        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled), isEnabled == false))
        using (ImRaii.PushFont(UiBuilder.IconFont)) {
            ImGui.Text(FontAwesomeIcon.ArrowLeft.ToIconString());
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            using (ImRaii.Tooltip()) {
                ImGui.Text(tooltipText);
                using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.HealerGreen, isEnabled && isActive))
                using (ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudViolet, isEnabled && isActive == false))
                using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled), isEnabled == false)) {
                    ImGui.Text($"此条设置{(isActive ? "已激活" : "未激活")}");
                    if (!isActive) {
                        if (isEnabled) {
                            ImGui.Text("正在优先使用另一条设置。");
                        } else {
                            ImGui.Text("此条设置已被禁用。");
                        }
                    }
                }
            }
        }
    }

    private static unsafe ushort GetModelIdForPlayer(GameObject* obj, ModelSlot slot) {
        if (obj == null) return ushort.MaxValue;
        if (obj->DrawObject == null) return ushort.MaxValue;
        if (obj->DrawObject->Object.GetObjectType() != ObjectType.CharacterBase) return ushort.MaxValue;
        var characterBase = (CharacterBase*)obj->DrawObject;
        if (characterBase->GetModelType() != CharacterBase.ModelType.Human) return ushort.MaxValue;
        var human = (Human*)obj->DrawObject;
        if (human == null) return ushort.MaxValue;
        return slot switch {
            ModelSlot.Feet => human->Feet.Id,
            ModelSlot.Top => human->Top.Id,
            ModelSlot.Legs => human->Legs.Id,
            _ => ushort.MaxValue
        };
    }

    private static unsafe string? GetModelPathForPlayer(GameObject* obj, ModelSlot slot) {
        if (obj == null) return null;
        if (obj->DrawObject == null) return null;
        if (obj->DrawObject->Object.GetObjectType() != ObjectType.CharacterBase) return null;
        var characterBase = (CharacterBase*)obj->DrawObject;
        if (characterBase->GetModelType() != CharacterBase.ModelType.Human) return null;
        var human = (Human*)obj->DrawObject;
        if (human == null) return null;
        if ((byte)slot > human->CharacterBase.SlotCount) return null;
        var modelArray = human->CharacterBase.Models;
        if (modelArray == null) return null;
        var feetModel = modelArray[(byte)slot];
        if (feetModel == null) return null;
        var modelResource = feetModel->ModelResourceHandle;
        if (modelResource == null) return null;
        return System.Text.Encoding.UTF8.GetString(modelResource->ResourceHandle.FileName.AsSpan());
    }

    private string? GetModelName(ushort modelId, ModelSlot slot, bool nullOnNoMatch = false) {
        if (modelId == 0) return "Smallclothes" + (slot == ModelSlot.Feet ? " (赤脚)" : "");

        if (shoeModelList.Value.TryGetValue((modelId, slot), out var shoeModel)) {
            return shoeModel.Name ?? $"Unknown#{modelId}";
        }

        return nullOnNoMatch ? null : $"Unknown#{modelId}";
    }

    private void ShowModelTooltip(ushort modelId, ModelSlot slot) {
        ImGui.BeginTooltip();

        try {
            if (modelId == 0) {
                ImGui.Text("Smallclothes (赤脚)");
                return;
            }

            if (shoeModelList.Value.TryGetValue((modelId, slot), out var shoeModel)) {
                foreach (var i in shoeModel.Items) {
                    ImGui.Text($"{i.Name.ToDalamudString().TextValue}");
                }
            } else {
                ImGui.Text($"未知物品 (Model#{modelId})");
            }
        } finally {
            ImGui.EndTooltip();
        }
    }

    public override void OnClose() {
        Plugin.SaveConfig();
        base.OnClose();
    }

    private bool MouseWithin(Vector2 min, Vector2 max) {
        var mousePos = ImGui.GetMousePos();
        return mousePos.X >= min.X && mousePos.Y <= max.X && mousePos.Y >= min.Y && mousePos.Y <= max.Y;
    }

    private void TableHeaderRow(params TableHeaderAlign[] aligns) {
        ImGui.TableNextRow();
        for (var i = 0; i < ImGui.TableGetColumnCount(); i++) {
            ImGui.TableNextColumn();
            var label = ImGui.TableGetColumnName(i);
            ImGui.PushID($"TableHeader_{i}");
            var align = aligns.Length <= i ? TableHeaderAlign.Left : aligns[i];

            switch (align) {
                case TableHeaderAlign.Center: {
                    var textSize = ImGui.CalcTextSize(label);
                    var space = ImGui.GetContentRegionAvail().X;
                    ImGui.TableHeader("");
                    ImGui.SameLine(space / 2f - textSize.X / 2f);
                    ImGui.Text(label);

                    break;
                }
                case TableHeaderAlign.Right: {
                    ImGui.TableHeader("");
                    var textSize = ImGui.CalcTextSize(label);
                    var space = ImGui.GetContentRegionAvail().X;
                    ImGui.SameLine(space - textSize.X);
                    ImGui.Text(label);
                    break;
                }
                default:
                    ImGui.TableHeader(label);
                    break;
            }

            ImGui.PopID();
        }
    }

    public void ToggleWithWarning() {
        if (IsOpen && hiddenStopwatch.ElapsedMilliseconds < 1000) {
            IsOpen = false;
        } else if (IsOpen == false) {
            IsOpen = true;
            notVisibleWarningCancellationTokenSource?.Cancel();
            notVisibleWarningCancellationTokenSource = new CancellationTokenSource();
            PluginService.Framework.RunOnTick(() => {
                if (notVisibleWarningCancellationTokenSource == null || notVisibleWarningCancellationTokenSource.IsCancellationRequested) return;

                // UI Should be visible but was never drawn
                var message = new SeStringBuilder();
                message.AddText("[");
                message.AddUiForeground($"{plugin.Name}", 48);
                message.AddText("] 设置窗口当前处于隐藏状态：");

                if (PluginService.ClientState.IsGPosing) {
                    message.AddText("处于集体动作");
                    message.AddUiForeground(37);
                    message.Add(clickAllowInGposePayload);
                    message.AddText("点击这里");
                    message.Add(RawPayload.LinkTerminator);
                    message.AddUiForegroundOff();
                    message.AddText("以允许在集体动作中显示设置窗口。");
                } else if (PluginService.PluginInterface.UiBuilder.CutsceneActive) {
                    message.AddText("处于过场动画");
                    message.AddUiForeground(37);
                    message.Add(clickAllowInCutscenePayload);
                    message.AddText("点击这里");
                    message.Add(RawPayload.LinkTerminator);
                    message.AddUiForegroundOff();
                    message.AddText("以允许在过场动画中显示设置窗口。");
                } else {
                    // Unknown reason, don't mention it at all
                    return;
                }

                PluginService.ChatGui.PrintError(message.Build());
            }, TimeSpan.FromMilliseconds(250), cancellationToken: notVisibleWarningCancellationTokenSource.Token);
        } else {
            notVisibleWarningCancellationTokenSource?.Cancel();
            IsOpen = false;
        }
    }

    private class ShoeModel {
        public readonly List<Item> Items = new();
        public ushort Id;

        private string? nameCache;
        public ModelSlot Slot;

        public string? Name {
            get {
                if (nameCache != null) return nameCache;
                nameCache = Items.Count switch {
                    0 => $"未知#{Id}",
                    1 => Items[0].Name.ToDalamudString().TextValue,
                    2 => string.Join("和", Items.Select(i => i.Name.ToDalamudString().TextValue)),
                    > 3 => $"{Items[0].Name.ToDalamudString().TextValue} & {Items.Count - 1} 个其他同模装备。",
                    _ => string.Join(", ", Items.Select(i => i.Name.ToDalamudString().TextValue))
                };

                switch (Slot) {
                    case ModelSlot.Legs: {
                        nameCache = $"[腿部装备] {nameCache}";
                        break;
                    }
                    case ModelSlot.Top: {
                        nameCache = $"[身体装备] {nameCache}";
                        break;
                    }
                }

                return nameCache;
            }
            set => nameCache = value;
        }
    }

    private enum TableHeaderAlign {
        Left,
        Center,
        Right
    }
}
