using System.Globalization;
using AwA.Arc;
using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private readonly List<ProviderModelEntry> _models = [];
    private IReadOnlyList<ProviderModelEntry> _candidates = [];
    private BuiltInProviderInfo? _builtin;
    private string _retryPolicy = "default";
    private bool _catalogEdited, _resetModels;
    private int _candidateOffset, _editIndex;
    private ProviderModelEntry? _draftModel;
    private bool EditingModel => _draftModel != null;

    private static bool SameModel(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private void ResetEditor(IReadOnlyList<ProviderModelEntry>? saved, BuiltInProviderInfo? builtin, string? retry)
    {
        _builtin = builtin;
        _models.Clear();
        _models.AddRange(saved is { Count: > 0 } ? saved : builtin?.DefaultModels ?? []);
        _retryPolicy = string.IsNullOrWhiteSpace(retry) ? "default" : retry;
        _candidates = [];
        _candidateOffset = 0;
        _draftModel = null;
        _catalogEdited = _resetModels = false;
    }

    private void RetryChoices(List<Node> fields)
    {
        Node Option(string key, string label) => SelectedBtn(label, () =>
        {
            _retryPolicy = key;
            _formDirty = true;
            _confirmDialog = null;
            Refresh();
        }, "retry-" + key, _retryPolicy == key, Busy);
        fields.Add(Note("重试策略"));
        fields.Add(Row(Option("default", "默认（仅临时错误）"), Option("normal", "仅临时错误"), Option("always", "所有错误")));
        if (_retryPolicy == "always") fields.Add(Note("所有错误都会重试，包括认证失败，可能增加等待时间和请求次数。"));
    }

    private string? ShowCandidates(IReadOnlyList<ProviderModelEntry> models)
    {
        _candidates = models.Where(m => !string.IsNullOrWhiteSpace(m.Id))
            .Select(m => m with { Id = m.Id.Trim() }).DistinctBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        _candidateOffset = 0;
        return _candidates.Count == 0 ? "没有可用的模型" : null;
    }

    private readonly Ref<Element> _modelForm = new();

    private void ModelList(List<Node> content)
    {
        var rows = new List<Node> { Note("修改列表后，点击「保存并应用」使配置生效。") };
        if (EditingModel)
        {
            ModelForm(rows, _draftModel!);
            var editor = Box("model-form", Block(_editIndex == _models.Count ? "添加模型" : "编辑模型", [..rows]));
            editor.Ref = _modelForm;
            content.Add(editor);
            return;
        }
        var tools = new List<Node> { Btn("添加模型", () => EditModel(_models.Count), "model-add", disabled: Busy) };
        if (_builtin?.DefaultModels is { Count: > 0 } defaults)
            tools.Add(Confirm("restore-models", "恢复默认模型", () =>
            {
                _models.Clear();
                _models.AddRange(defaults);
                _fields["provider-model"] = _builtin.DefaultModel ?? defaults[0].Id;
                _resetModels = true;
                _catalogEdited = false;
                Refresh();
            }, css: "model-restore"));
        rows.Add(Row([..tools]));
        for (int i = 0; i < _models.Count; i++)
        {
            int index = i;
            var m = _models[i];
            bool active = SameModel(m.Id, Get("provider-model"));
            var item = Box("dg-admin-stack",
                Note($"{m.DisplayName ?? m.Id} · {m.Id} · 上下文 {m.ContextWindow} · 输出 {m.MaxOutputTokens}" +
                    (m.SupportsTextInput ? " · 文本" : "") + (m.SupportsImageInput ? " · 图片" : "") + (m.SupportsReasoning ? " · 推理" : "")),
                Row(SelectedBtn(active ? "默认模型" : "设为默认", () => { _fields["provider-model"] = m.Id; _formDirty = true; Refresh(); },
                        $"model-default-{i}", active, Busy || active),
                    Btn("编辑", () => EditModel(index), $"model-edit-{i}", disabled: Busy),
                    Btn("上移", () => MoveModel(index, -1), $"model-up-{i}", disabled: Busy || i == 0),
                    Btn("下移", () => MoveModel(index, 1), $"model-down-{i}", disabled: Busy || i == _models.Count - 1),
                    Confirm($"remove-model-{i}", "移除", () =>
                    {
                        _models.RemoveAt(index);
                        if (active) _fields["provider-model"] = _models.FirstOrDefault()?.Id ?? "";
                        CatalogChanged();
                    }, css: $"model-remove-{i}", danger: true,
                    description: $"从列表移除「{m.Id}」。点击「保存并应用」后生效。")));
            item.Key = m.Id;
            rows.Add(item);
        }
        content.Add(Block($"模型列表（{_models.Count}）", [..rows]));
        if (_candidates.Count == 0) return;
        const int page = 12;
        var candidates = new List<Node>();
        foreach (var m in _candidates.Skip(_candidateOffset).Take(page))
        {
            bool exists = _models.Any(x => SameModel(x.Id, m.Id));
            var candidateBtn = Btn((exists ? "已添加 · " : "添加 · ") + m.Id, () =>
            {
                _models.Add(m);
                if (Get("provider-model") == "") _fields["provider-model"] = m.Id;
                CatalogChanged();
            }, "candidate-" + candidates.Count, disabled: Busy || exists);
            candidateBtn.Key = m.Id;
            candidates.Add(candidateBtn);
        }
        void Page(int change) { _candidateOffset += change; Refresh(); }
        content.Add(Block($"获取到的模型（{_candidates.Count}）", Row([..candidates]),
            Row(Btn("上一页", () => Page(-page), disabled: Busy || _candidateOffset == 0),
                Btn("下一页", () => Page(page), disabled: Busy || _candidateOffset + page >= _candidates.Count),
                Btn("关闭候选列表", () => { _candidates = []; Refresh(); }, disabled: Busy))));
    }

    private void CatalogChanged()
    {
        _catalogEdited = true;
        _resetModels = false;
        _confirmDialog = null;
        Status("");
    }

    private void MoveModel(int index, int direction)
    {
        int other = index + direction;
        (_models[index], _models[other]) = (_models[other], _models[index]);
        CatalogChanged();
    }

    private void EditModel(int index)
    {
        _editIndex = index;
        var m = _draftModel = index == _models.Count ? new ProviderModelEntry("") : _models[index];
        _fields["model-id"] = m.Id;
        _fields["model-name"] = m.DisplayName ?? "";
        _fields["model-context"] = m.ContextWindow.ToString(CultureInfo.InvariantCulture);
        _fields["model-output"] = m.MaxOutputTokens.ToString(CultureInfo.InvariantCulture);
        _confirmDialog = null;
        Status("");
        RevealResult(_modelForm);
    }

    private void ModelForm(List<Node> fields, ProviderModelEntry m)
    {
        Node Flag(string id, string label, bool value, Func<bool, ProviderModelEntry> update, bool locked = false) =>
            new Switch { Id = id, Checked = value, Label = label, Disabled = Busy || locked,
                CheckedChanged = on => { _draftModel = update(on); Refresh(); } };
        fields.Add(Field("model-id", "模型 ID"));
        fields.Add(Field("model-name", "显示名称（可选）"));
        fields.Add(Field("model-context", "上下文窗口（tokens，支持 128K、1.5M）"));
        fields.Add(Field("model-output", "最大输出（tokens）"));
        fields.Add(Row(Flag("model-text", "文本输入", m.SupportsTextInput, v => m with { SupportsTextInput = v }, !m.SupportsImageInput && m.SupportsTextInput),
            Flag("model-image", "图片输入", m.SupportsImageInput, v => m with { SupportsImageInput = v }, !m.SupportsTextInput && m.SupportsImageInput),
            Flag("model-reasoning", "支持推理", m.SupportsReasoning, v => m with { SupportsReasoning = v })));
        fields.Add(Row(Btn("应用到列表", () => ApplyModel(m), "model-apply", true, Busy),
            Btn("取消编辑", () => { _draftModel = null; Status(""); }, "model-cancel", disabled: Busy)));
    }

    private static int Capacity(string text)
    {
        int scale = text.LastOrDefault() switch { 'k' or 'K' => 1000, 'm' or 'M' => 1000000, _ => 1 };
        if (scale != 1) text = text[..^1].Trim();
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            || value <= 0 || value > (decimal)int.MaxValue / scale) return 0;
        var tokens = value * scale;
        return tokens == decimal.Truncate(tokens) ? (int)tokens : 0;
    }

    private void ApplyModel(ProviderModelEntry draft)
    {
        string id = Get("model-id");
        if (id.Length == 0 || id.IndexOfAny([',', '，', ';']) >= 0)
        { Status("请填写单个模型 ID"); return; }
        if (_models.Where((_, i) => i != _editIndex).Any(m => SameModel(m.Id, id)))
        { Status("模型 ID 已存在"); return; }
        int context = Capacity(Get("model-context")), output = Capacity(Get("model-output"));
        if (context == 0 || output == 0 || output > context)
        { Status("容量必须为正整数，最大输出不能超过上下文窗口"); return; }
        if (!draft.SupportsTextInput && !draft.SupportsImageInput)
        { Status("请至少选择一种输入类型"); return; }
        var model = draft with { Id = id, DisplayName = Optional("model-name"), ContextWindow = context, MaxOutputTokens = output };
        if (_editIndex == _models.Count) _models.Add(model);
        else _models[_editIndex] = model;
        if (Get("provider-model") == "" || SameModel(Get("provider-model"), draft.Id)) _fields["provider-model"] = id;
        _draftModel = null;
        CatalogChanged();
    }
}
