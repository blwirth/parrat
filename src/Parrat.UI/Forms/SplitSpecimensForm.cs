using System.Diagnostics;
using Parrat.Core.Interfaces;
using Parrat.Core.Models;

namespace Parrat.UI.Forms;

/// <summary>
/// Split Specimens: every message of the loaded HL7 file and what the split
/// makes of it, before anything is written. The source message's segments
/// are colored by the specimen message they go to, grey for the ones every
/// specimen's message gets; the messages written from it are shown beside it,
/// with the fields the split rewrites in bold.
/// </summary>
public class SplitSpecimensForm : ParratFormBase
{
    private static readonly Color SharedBack = Color.FromArgb(0xE4, 0xE4, 0xE4);
    private static readonly Color PlainHeaderBack = Color.FromArgb(0xD0, 0xD0, 0xD0);
    private static readonly Color ProblemBack = Color.FromArgb(0xF8, 0xC8, 0xC8);
    private static readonly Color ProblemHeaderBack = Color.FromArgb(0xEE, 0x9F, 0x9F);
    private static readonly Color KeptWholeRowBack = Color.FromArgb(255, 228, 196);
    private static readonly Color ChangedFore = Color.FromArgb(0xB0, 0x00, 0x20);

    /// <summary>Specimen 1, 2, 3... in turn; after the last the colors start over.</summary>
    private static readonly Color[] SpecimenBack =
    {
        Color.FromArgb(0xD6, 0xE8, 0xFF), Color.FromArgb(0xD9, 0xF2, 0xD9), Color.FromArgb(0xFF, 0xE3, 0xC7),
        Color.FromArgb(0xEA, 0xDC, 0xF8), Color.FromArgb(0xFF, 0xF3, 0xB8), Color.FromArgb(0xD2, 0xF0, 0xEE),
        Color.FromArgb(0xF9, 0xD9, 0xE6), Color.FromArgb(0xE6, 0xE0, 0xD2)
    };

    private static readonly Color[] SpecimenHeaderBack =
    {
        Color.FromArgb(0x9C, 0xC4, 0xF7), Color.FromArgb(0xA6, 0xDC, 0xA6), Color.FromArgb(0xF7, 0xBE, 0x85),
        Color.FromArgb(0xC9, 0xA8, 0xEC), Color.FromArgb(0xF2, 0xDC, 0x6B), Color.FromArgb(0x93, 0xD6, 0xD0),
        Color.FromArgb(0xED, 0xA9, 0xC4), Color.FromArgb(0xC9, 0xBC, 0x9C)
    };

    private readonly ISpecimenSplitService _service;
    private readonly string _sourcePath;
    private readonly IParratLogger _logger;
    private readonly SpecimenSplitPlan _plan;

    private Label _lblSummary = null!;
    private ComboBox _cmbShow = null!;
    private Button _btnPrevious = null!;
    private Button _btnNext = null!;
    private Button _btnWrite = null!;
    private DataGridView _gridMessages = null!;
    private DataGridView _gridSource = null!;
    private DataGridView _gridOutput = null!;
    private SplitContainer _splitMain = null!;
    private SplitContainer _splitPanes = null!;
    private Font? _paneBold;

    /// <summary>The panes' font in bold, for message headings and rewritten fields.</summary>
    private Font PaneBold => _paneBold ??= new Font(_gridSource.Font, FontStyle.Bold);

    /// <summary>A row of the source or output pane.</summary>
    private sealed record PaneRow(string In, string Text, Color Back, bool Header = false, int ChangedField = -1);

    public SplitSpecimensForm(ISpecimenSplitService service, IReadOnlyList<Hl7Message> messages, string sourcePath, IParratLogger logger)
    {
        _service = service;
        _sourcePath = sourcePath;
        _logger = logger;
        _plan = service.Plan(messages);
        InitializeComponents();
        ShowMessages();
    }

    /// <summary>The plan on screen.</summary>
    public SpecimenSplitPlan Plan => _plan;

    private void InitializeComponents()
    {
        Text = $"Split Specimens - Preview - {Path.GetFileName(_sourcePath)}";
        Width = 1300;
        Height = 860;
        MinimumSize = new Size(1000, 600);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        int clientWidth = ClientSize.Width;
        var topPanel = new Panel { Size = new Size(clientWidth, 76), Dock = DockStyle.Top };

        _lblSummary = new Label
        {
            Name = "lblSummary",
            Location = new Point(10, 12),
            Size = new Size(clientWidth - 20, 20),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AutoEllipsis = true,
            Text = Summary(),
            AccessibleRole = AccessibleRole.StatusBar
        };

        var lblShow = new Label { Text = "&Show:", Location = new Point(10, 45), AutoSize = true };
        _cmbShow = new ComboBox
        {
            Name = "cmbShow",
            Location = new Point(58, 41),
            Width = 190,
            DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "Show"
        };
        _cmbShow.Items.AddRange(new object[]
        {
            $"All messages ({_plan.Messages.Count})",
            $"Split ({_plan.SplitCount})",
            $"Kept whole ({_plan.KeptWholeCount})",
            $"One specimen ({_plan.SingleCount})"
        });
        _cmbShow.SelectedIndex = 0;
        _cmbShow.SelectedIndexChanged += (_, _) => ShowMessages();

        _btnPrevious = new Button { Name = "btnPrevious", Text = "◀ &Previous", Location = new Point(262, 39), Size = new Size(100, 27) };
        _btnPrevious.Click += (_, _) => Step(-1);
        _btnNext = new Button { Name = "btnNext", Text = "&Next ▶", Location = new Point(368, 39), Size = new Size(100, 27) };
        _btnNext.Click += (_, _) => Step(1);

        _btnWrite = new Button
        {
            Name = "btnWrite",
            Text = "&Write Split File...",
            Location = new Point(clientWidth - 170, 37),
            Size = new Size(160, 30),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Enabled = _plan.SplitCount > 0
        };
        _btnWrite.Click += (_, _) => OnWrite();

        topPanel.Controls.AddRange(new Control[] { _lblSummary, lblShow, _cmbShow, _btnPrevious, _btnNext, _btnWrite });

        // ── Top: the file's messages ──
        _gridMessages = new DataGridView
        {
            Name = "gridMessages",
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            BackgroundColor = SystemColors.Window,
            AccessibleName = "Messages"
        };
        _gridMessages.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        _gridMessages.Columns.Add(new DataGridViewTextBoxColumn { Name = "Number", HeaderText = "#", ValueType = typeof(int) });
        _gridMessages.Columns.Add("ControlId", "Control ID");
        _gridMessages.Columns.Add("Patient", "Patient");
        _gridMessages.Columns.Add(new DataGridViewTextBoxColumn { Name = "Specimens", HeaderText = "Specimens", ValueType = typeof(int) });
        _gridMessages.Columns.Add("Result", "Result");
        _gridMessages.Columns.Add("Writes", "Writes");
        _gridMessages.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Sites",
            HeaderText = "Sites",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            MinimumWidth = 120
        });
        // CurrentCellChanged, not SelectionChanged: the selection changes before
        // CurrentRow moves to the new row, so the panes would show the last one.
        _gridMessages.CurrentCellChanged += (_, _) => ShowSelected();

        // ── Bottom: the source message beside what is written from it ──
        _gridSource = MakePane("gridSource", "Source message", "To");
        _gridOutput = MakePane("gridOutput", "Messages written", "In");
        _gridOutput.CellPainting += OnOutputCellPainting;

        _splitPanes = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        _splitPanes.Panel1.Controls.Add(_gridSource);
        _splitPanes.Panel1.Controls.Add(MakeHeading("Source Message:"));
        _splitPanes.Panel2.Controls.Add(_gridOutput);
        _splitPanes.Panel2.Controls.Add(MakeHeading("Messages Written:"));

        _splitMain = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        _splitMain.Panel1.Controls.Add(_gridMessages);
        _splitMain.Panel2.Controls.Add(_splitPanes);

        Controls.Add(_splitMain);
        Controls.Add(topPanel);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _paneBold?.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        SetSplitter(_splitMain, 0.3);
        SetSplitter(_splitPanes, 0.5);
        SizeMessageColumns();
        ShowSelected();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Page Up and Page Down step through the messages from anywhere in the window.
        if (e.KeyCode is Keys.PageDown or Keys.PageUp && !_gridMessages.Focused)
        {
            Step(e.KeyCode == Keys.PageDown ? 1 : -1);
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    private static void SetSplitter(SplitContainer split, double fraction)
    {
        int total = split.Orientation == Orientation.Vertical ? split.Width : split.Height;
        int distance = (int)((total - split.SplitterWidth) * fraction);
        int max = total - split.SplitterWidth - split.Panel2MinSize;
        if (distance >= split.Panel1MinSize && distance <= max)
            split.SplitterDistance = distance;
    }

    private static Label MakeHeading(string text) => new()
    {
        Text = text,
        Dock = DockStyle.Top,
        Height = 22,
        Padding = new Padding(5, 5, 0, 0)
    };

    private static DataGridView MakePane(string name, string accessibleName, string inHeader)
    {
        var grid = new DataGridView
        {
            Name = name,
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            AllowUserToResizeColumns = false,
            RowHeadersVisible = false,
            ColumnHeadersVisible = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = true,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            CellBorderStyle = DataGridViewCellBorderStyle.None,
            BackgroundColor = SystemColors.Window,
            Font = new Font("Consolas", 9),
            ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText,
            AccessibleName = accessibleName
        };
        grid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "In",
            HeaderText = inHeader,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleCenter }
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Segment", HeaderText = "Segment", SortMode = DataGridViewColumnSortMode.NotSortable });
        return grid;
    }

    private string Summary()
    {
        var split = _plan.SplitCount == 0
            ? "none to split"
            : $"{_plan.SplitCount} split into {_plan.SpecimenMessageCount}";
        return $"{_plan.Messages.Count} messages: {split}, {_plan.SingleCount} with one specimen, {_plan.KeptWholeCount} kept whole. " +
               $"Writes {_plan.OutputCount} messages.";
    }

    private IEnumerable<SpecimenSplitMessage> ShownMessages => _cmbShow.SelectedIndex switch
    {
        1 => _plan.Messages.Where(m => m.Outcome == SpecimenSplitOutcome.Split),
        2 => _plan.Messages.Where(m => m.Outcome == SpecimenSplitOutcome.KeptWhole),
        3 => _plan.Messages.Where(m => m.Outcome == SpecimenSplitOutcome.Single),
        _ => _plan.Messages
    };

    private void ShowMessages()
    {
        _gridMessages.SuspendLayout();
        _gridMessages.Rows.Clear();
        foreach (var message in ShownMessages)
        {
            int index = _gridMessages.Rows.Add(
                message.Number, message.ControlId, message.Patient, message.Specimens, Result(message), Writes(message),
                string.Join("; ", message.Sites.Select((site, i) => $"{i + 1}. {(site.Length > 0 ? site : "(no SITE:)")}")));
            var row = _gridMessages.Rows[index];
            row.Tag = message;
            if (message.Outcome == SpecimenSplitOutcome.KeptWhole)
                row.DefaultCellStyle.BackColor = KeptWholeRowBack;
        }
        _gridMessages.ResumeLayout();
        if (_gridMessages.Rows.Count > 0)
            _gridMessages.CurrentCell = _gridMessages.Rows[0].Cells["Number"];
        ShowSelected();
    }

    private static string Result(SpecimenSplitMessage message) => message.Outcome switch
    {
        SpecimenSplitOutcome.Split => $"Split into {message.Outputs.Count}",
        SpecimenSplitOutcome.KeptWhole => $"Kept whole: specimen {message.ProblemSpecimen} has {message.Problem}",
        _ => message.Specimens == 0 ? "No OBR" : "One specimen"
    };

    private static string Writes(SpecimenSplitMessage message) => message.Outputs.Count == 1
        ? $"#{message.Outputs[0].Number}"
        : $"#{message.Outputs[0].Number}-{message.Outputs[^1].Number}";

    private void SizeMessageColumns()
    {
        foreach (DataGridViewColumn column in _gridMessages.Columns)
            if (column.Name != "Sites")
                column.Width = column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.AllCells, true);
    }

    private void Step(int by)
    {
        if (_gridMessages.Rows.Count == 0) return;
        int at = _gridMessages.CurrentRow?.Index ?? 0;
        int next = Math.Clamp(at + by, 0, _gridMessages.Rows.Count - 1);
        _gridMessages.CurrentCell = _gridMessages.Rows[next].Cells["Number"];
    }

    private SpecimenSplitMessage? Selected => _gridMessages.CurrentRow?.Tag as SpecimenSplitMessage;

    private void ShowSelected()
    {
        var message = Selected;
        _btnPrevious.Enabled = message != null && _gridMessages.CurrentRow!.Index > 0;
        _btnNext.Enabled = message != null && _gridMessages.CurrentRow!.Index < _gridMessages.Rows.Count - 1;
        Fill(_gridSource, message == null ? new List<PaneRow>() : SourceRows(message));
        Fill(_gridOutput, message == null ? new List<PaneRow>() : OutputRows(message));
    }

    private static Color Back(int specimen) => SpecimenBack[(specimen - 1) % SpecimenBack.Length];
    private static Color HeaderBack(int specimen) => SpecimenHeaderBack[(specimen - 1) % SpecimenHeaderBack.Length];

    private static List<PaneRow> SourceRows(SpecimenSplitMessage message)
    {
        if (message.Outcome == SpecimenSplitOutcome.Single)
            return message.Source.Select(line => new PaneRow("", line.Text, SystemColors.Window)).ToList();

        return message.Source.Select(line =>
        {
            if (line.Specimen == SpecimenSplitSourceLine.Shared)
                return new PaneRow("All", line.Text, SharedBack);
            var back = message.Outcome == SpecimenSplitOutcome.KeptWhole && line.Specimen == message.ProblemSpecimen
                ? ProblemBack
                : Back(line.Specimen);
            return new PaneRow(line.Specimen.ToString(), line.Text, back);
        }).ToList();
    }

    private static List<PaneRow> OutputRows(SpecimenSplitMessage message)
    {
        var rows = new List<PaneRow>();
        if (message.Outcome != SpecimenSplitOutcome.Split)
        {
            var output = message.Outputs[0];
            var note = message.Outcome == SpecimenSplitOutcome.KeptWhole
                ? $"copied unchanged: specimen {message.ProblemSpecimen} has {message.Problem}"
                : "copied unchanged";
            rows.Add(new PaneRow("", $"#{output.Number}  {output.ControlId}  {note}",
                message.Outcome == SpecimenSplitOutcome.KeptWhole ? ProblemHeaderBack : PlainHeaderBack, Header: true));
            rows.AddRange(output.Lines.Select(line => new PaneRow("", line.Text, SystemColors.Window)));
            return rows;
        }

        foreach (var output in message.Outputs)
        {
            if (rows.Count > 0) rows.Add(new PaneRow("", "", SystemColors.Window));
            var site = output.Site.Length > 0 ? output.Site : "(no SITE:)";
            rows.Add(new PaneRow("", $"#{output.Number}  {output.ControlId}  {site}", HeaderBack(output.Specimen), Header: true));
            foreach (var line in output.Lines)
            {
                rows.Add(line.Shared
                    ? new PaneRow("All", line.Text, SharedBack, ChangedField: line.ChangedField)
                    : new PaneRow(output.Specimen.ToString(), line.Text, Back(output.Specimen), ChangedField: line.ChangedField));
            }
        }
        return rows;
    }

    private void Fill(DataGridView grid, List<PaneRow> rows)
    {
        grid.SuspendLayout();
        grid.Rows.Clear();
        var bold = PaneBold;
        foreach (var paneRow in rows)
        {
            int index = grid.Rows.Add(paneRow.In, paneRow.Text);
            var row = grid.Rows[index];
            row.Tag = paneRow;
            row.DefaultCellStyle.BackColor = paneRow.Back;
            if (paneRow.Header) row.DefaultCellStyle.Font = bold;
        }

        // The segment column is as wide as its longest line, so long OBX
        // segments scroll sideways instead of being cut off.
        var inWidth = TextRenderer.MeasureText("All", bold).Width + 16;
        grid.Columns["In"]!.Width = inWidth;
        int longest = rows.Count == 0 ? 0 : rows.Max(r => TextRenderer.MeasureText(r.Text, r.Header ? bold : grid.Font, Size.Empty, TextFormatFlags.NoPadding).Width);
        grid.Columns["Segment"]!.Width = Math.Max(grid.ClientSize.Width - inWidth - SystemInformation.VerticalScrollBarWidth, longest + 16);
        grid.ResumeLayout();
        grid.ClearSelection();
        if (grid.IsHandleCreated && grid.Rows.Count > 0)
            grid.FirstDisplayedScrollingColumnIndex = 0;
    }

    /// <summary>Draws a rewritten field in bold, in the changed color.</summary>
    private void OnOutputCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex != 1 || e.Graphics == null) return;
        if (_gridOutput.Rows[e.RowIndex].Tag is not PaneRow { ChangedField: >= 0 } row) return;

        var fields = row.Text.Split('|');
        int start = fields.Take(row.ChangedField).Sum(f => f.Length + 1);
        int length = fields[row.ChangedField].Length;
        var before = row.Text[..start];
        var changed = row.Text.Substring(start, length);
        var after = row.Text[(start + length)..];

        bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
        e.PaintBackground(e.CellBounds, selected);
        var font = e.CellStyle!.Font ?? _gridOutput.Font;
        var bold = PaneBold;
        var fore = selected ? e.CellStyle.SelectionForeColor : e.CellStyle.ForeColor;
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;

        var bounds = e.CellBounds;
        int x = bounds.X + 2;
        foreach (var (part, partFont, color) in new[] { (before, font, fore), (changed, bold, selected ? fore : ChangedFore), (after, font, fore) })
        {
            if (part.Length == 0) continue;
            TextRenderer.DrawText(e.Graphics, part, partFont, new Rectangle(x, bounds.Y, bounds.Right - x, bounds.Height), color, flags);
            x += TextRenderer.MeasureText(e.Graphics, part, partFont, Size.Empty, flags).Width;
        }
        e.Handled = true;
    }

    private void OnWrite()
    {
        var suggested = _service.DefaultOutputPath(_sourcePath);
        using var sfd = new SaveFileDialog
        {
            Title = "Save Split File",
            Filter = "HL7 files (*.hl7)|*.hl7|All files (*.*)|*.*",
            FileName = Path.GetFileName(suggested),
            InitialDirectory = Path.GetDirectoryName(suggested),
            OverwritePrompt = true
        };
        if (sfd.ShowDialog(this) != DialogResult.OK) return;

        if (string.Equals(Path.GetFullPath(sfd.FileName), Path.GetFullPath(_sourcePath), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Choose another name: this is the file being split.", "Split Specimens",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            _service.Write(_plan, sfd.FileName);
        }
        catch (Exception ex)
        {
            _logger.LogError("Split Specimens: write failed", "MODIFY_HL7", ex);
            MessageBox.Show(this, $"Could not write the split file: {ex.Message}", "Split Specimens",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        _logger.Log("INFO", $"Split Specimens: {_plan.SplitCount} messages split into {_plan.SpecimenMessageCount}, " +
                            $"{_plan.OutputCount} written to {Path.GetFileName(sfd.FileName)}", "MODIFY_HL7");

        var answer = MessageBox.Show(this,
            $"Wrote {_plan.OutputCount} messages: {_plan.SplitCount} split into {_plan.SpecimenMessageCount}.\n\nSaved to:\n{sfd.FileName}\n\nOpen containing folder?",
            "Split Specimens Complete", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (answer == DialogResult.Yes && OperatingSystem.IsWindows())
            Process.Start("explorer.exe", $"/select,\"{sfd.FileName}\"");

        DialogResult = DialogResult.OK;
        Close();
    }
}
