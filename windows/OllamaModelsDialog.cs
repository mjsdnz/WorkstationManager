using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

internal sealed class OllamaModelsDialog : Form
{
    private readonly ListView modelList;

    internal OllamaModelsDialog(string target, IEnumerable<OllamaModel> models, Font font)
    {
        Text = "Ollama 本地模型 · " + target;
        ClientSize = new Size(555, 350);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        Font = font;
        modelList = new ListView { Left = 14, Top = 44, Width = 527, Height = 246, View = View.Details,
            FullRowSelect = true, MultiSelect = false, HideSelection = false, AccessibleName = "已安装的本地模型" };
        modelList.Columns.Add("模型", 260);
        modelList.Columns.Add("大小", 120);
        modelList.Columns.Add("状态", 118);
        foreach (var model in models)
            modelList.Items.Add(new ListViewItem(new[] { model.name, (model.size / 1073741824d).ToString("0.00") + " GiB",
                model.loaded ? "已加载" : "已安装，未加载" }) { Tag = model });
        var message = new Label { Left = 14, Top = 15, Width = 527, Height = 24, Text = modelList.Items.Count == 0
            ? "该 Ollama 服务目前没有已安装的本地模型。" : "选择本地模型后可运行一次固定提示词验收。" };
        var verify = new Button { Text = "验证所选模型", Left = 294, Top = 304, Width = 130, Height = 32,
            DialogResult = DialogResult.OK, Enabled = false };
        var close = new Button { Text = "关闭", Left = 435, Top = 304, Width = 106, Height = 32, DialogResult = DialogResult.Cancel };
        modelList.SelectedIndexChanged += (_, __) => verify.Enabled = SelectedModel != null;
        Controls.AddRange(new Control[] { message, modelList, verify, close });
        AcceptButton = verify;
        CancelButton = close;
    }

    internal OllamaModel SelectedModel => modelList.SelectedItems.Count == 0 ? null : (OllamaModel)modelList.SelectedItems[0].Tag;
}
