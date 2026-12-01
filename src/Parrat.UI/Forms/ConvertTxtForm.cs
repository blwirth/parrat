using System.Diagnostics;
using System.Text;
using Parrat.Core.Interfaces;
using Parrat.Core.Models;

namespace Parrat.UI.Forms;

/// <summary>
/// Convert .txt to .hl7: parses a pathology text report with one facility's
/// parser and shows every parsed case before anything is written, so a parser
/// that no longer fits the source layout is visible up front.
/// Ported from button-handlers/btnConvertTxt.ps1.
/// </summary>
public class ConvertTxtForm : ParratFormBase
{
    private const string MissingText = "(missing)";

    private static readonly Color MissingBackColor = Color.FromArgb(255, 228, 196);
    private static readonly Color MissingSelectedBackColor = Color.FromArgb(150, 80, 0);
    private static readonly Color EditedBackColor = Color.FromArgb(208, 230, 255);
    private static readonly Color EditedSelectedBackColor = Color.FromArgb(0, 60, 130);

    /// <summary>The grid columns that can be corrected by hand, and the field each one holds.</summary>
    private static readonly Dictionary<string, (PathologyTextField Field, string Label)> EditableColumns = new()
    {
        ["PatientName"] = (PathologyTextField.PatientName, "Patient name"),
        ["MRN"] = (PathologyTextField.MedicalRecordNumber, "MRN"),
        ["DOB"] = (PathologyTextField.BirthDate, "DOB"),
        ["Sex"] = (PathologyTextField.Sex, "Sex"),
        ["PathReportID"] = (PathologyTextField.PathReportID, "Path report ID"),
        ["SpecimenDate"] = (PathologyTextField.SpecimenDate, "Specimen date")
    };
    private static readonly Color StatusBusy = Color.FromArgb(0, 0, 170);
    private static readonly Color StatusGood = Color.FromArgb(0, 110, 0);
    private static readonly Color StatusWarn = Color.FromArgb(150, 80, 0);
    private static readonly Color StatusBad = Color.FromArgb(180, 0, 0);

    private readonly IConvertTxtService _convertTxtService;
    private readonly IParratLogger _logger;

    private TextBox _txtInput = null!;
    private Button _btnBrowse = null!;
    private ComboBox _cmbFacility = null!;
    private Button _btnConvert = null!;
    private Label _lblStatus = null!;
    private DataGridView _gridCases = null!;
    private TextBox _txtDetails = null!;
    private TextBox _txtOriginal = null!;
    private TextBox _txtHl7 = null!;
    private SplitContainer _splitMain = null!;
    private SplitContainer _splitRight = null!;
    private SplitContainer _splitBottom = null!;

    private PathologyTextPreview? _preview;
    private bool _suppressFacilityReload;
    private bool _facilityDetected;
    private bool _hasUnsavedEdits;
    private Font? _editedFont;

    public ConvertTxtForm(IConvertTxtService convertTxtService, IParratLogger logger)
    {
        _convertTxtService = convertTxtService;
        _logger = logger;
        InitializeComponents();
    }

    /// <summary>
    /// Parses a file as if it had been picked with Browse, optionally
    /// switching the facility first.
    /// </summary>
    public void LoadFile(string inputPath, string? facilityName = null)
    {
        _txtInput.Text = inputPath;
        if (facilityName == null)
        {
            LoadNewFile();
            return;
        }

        SelectFacility(facilityName);
        _facilityDetected = false;
        LoadAndPreview();
    }

    /// <summary>
    /// Parses the file named in the input box after picking its facility from
    /// the file name. When the name gives nothing away, the facility already
    /// selected is kept.
    /// </summary>
    private void LoadNewFile()
    {
        if (!ConfirmDiscardEdits()) return;

        var detected = _convertTxtService.DetectFacility(_txtInput.Text.Trim().Trim('"'));
        _facilityDetected = detected != null && SelectFacility(detected);
        LoadAndPreview();
    }

    private bool SelectFacility(string facilityName)
    {
        if (!_cmbFacility.Items.Contains(facilityName)) return false;

        _suppressFacilityReload = true;
        try { _cmbFacility.SelectedItem = facilityName; }
        finally { _suppressFacilityReload = false; }
        return true;
    }

    private void InitializeComponents()
    {
        Text = "Convert Pathology Text to HL7";
        Width = 1200;
        Height = 800;
        MinimumSize = new Size(1000, 600);
        StartPosition = FormStartPosition.CenterScreen;

        // ── Top: input file, facility, convert ──
        // Sized to the form before anything is added, so the right-anchored
        // controls measure their margins against the real width.
        int clientWidth = ClientSize.Width;
        var topPanel = new Panel { Size = new Size(clientWidth, 110), Dock = DockStyle.Top };

        var lblInput = new Label
        {
            Text = "&Input file:",
            Location = new Point(10, 12),
            AutoSize = true
        };

        _txtInput = new TextBox
        {
            Name = "txtInput",
            Location = new Point(10, 34),
            Width = clientWidth - 120,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AccessibleName = "Input file"
        };
        _txtInput.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
            LoadNewFile();
        };

        _btnBrowse = new Button
        {
            Name = "btnBrowse",
            Text = "&Browse...",
            Location = new Point(clientWidth - 100, 32),
            Size = new Size(90, 27),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        _btnBrowse.Click += (_, _) => OnBrowse();

        var lblFacility = new Label
        {
            Text = "&Facility:",
            Location = new Point(10, 73),
            AutoSize = true
        };

        _cmbFacility = new ComboBox
        {
            Name = "cmbFacility",
            Location = new Point(70, 69),
            Width = 150,
            DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "Facility"
        };
        _cmbFacility.Items.AddRange(_convertTxtService.FacilityNames.Cast<object>().ToArray());
        if (_cmbFacility.Items.Count > 0)
            _cmbFacility.SelectedIndex = 0;
        _cmbFacility.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressFacilityReload) return;

            if (!ConfirmDiscardEdits())
            {
                // Put the dropdown back on the facility the cases were parsed with.
                if (_preview != null) SelectFacility(_preview.FacilityName);
                return;
            }

            // Chosen by hand from here on.
            _facilityDetected = false;
            if (!string.IsNullOrWhiteSpace(_txtInput.Text))
                LoadAndPreview();
        };

        _btnConvert = new Button
        {
            Name = "btnConvert",
            Text = "&Convert to HL7",
            Location = new Point(235, 66),
            Size = new Size(150, 30),
            Enabled = false
        };
        _btnConvert.Click += (_, _) => OnConvert();

        _lblStatus = new Label
        {
            Name = "lblStatus",
            Text = "Select input file to begin",
            Location = new Point(398, 73),
            Size = new Size(clientWidth - 408, 20),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AutoEllipsis = true,
            AccessibleName = "Status",
            AccessibleRole = AccessibleRole.StatusBar
        };

        topPanel.Controls.AddRange(new Control[]
        {
            lblInput, _txtInput, _btnBrowse, lblFacility, _cmbFacility, _btnConvert, _lblStatus
        });

        // ── Left: parsed cases ──
        _gridCases = new DataGridView
        {
            Name = "gridCases",
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.AllCells,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            BackgroundColor = SystemColors.Window,
            AccessibleName = "Parsed cases"
        };
        // Keeps each header on one line; wrapped headers let the columns size narrower than their titles.
        _gridCases.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        _gridCases.Columns.Add(new DataGridViewTextBoxColumn { Name = "CaseNum", HeaderText = "Case #", ValueType = typeof(int), ReadOnly = true });
        _gridCases.Columns.Add("PatientName", "Patient Name");
        _gridCases.Columns.Add("MRN", "MRN");
        _gridCases.Columns.Add("DOB", "DOB");
        _gridCases.Columns.Add("Sex", "Sex");
        _gridCases.Columns.Add("PathReportID", "Path Report ID");
        _gridCases.Columns.Add("SpecimenDate", "Specimen Date");
        _gridCases.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "TextLines",
            HeaderText = "Text Lines",
            ValueType = typeof(int),
            ReadOnly = true,
            // Takes whatever width is left, so the grid only scrolls sideways
            // when the columns genuinely do not fit.
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            MinimumWidth = 80
        });
        _gridCases.SelectionChanged += (_, _) => ShowSelectedCase();
        _gridCases.EditingControlShowing += (_, e) =>
        {
            // The placeholder is not a value: start the correction from empty.
            if (e.Control is TextBox editor && editor.Text == MissingText)
                editor.Text = "";
        };
        _gridCases.CellValidating += OnCellValidating;
        _gridCases.CellEndEdit += OnCellEndEdit;

        _splitMain = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        _splitMain.Panel1.Controls.Add(_gridCases);
        _splitMain.Panel1.Controls.Add(MakeHeading("Parsed Cases (double-click a cell to correct it):"));

        // ── Right: details over original text over HL7 preview ──
        _txtDetails = MakeTextPane("txtDetails", "Case details", ScrollBars.Vertical, wordWrap: true);
        _txtOriginal = MakeTextPane("txtOriginal", "Original text", ScrollBars.Both, wordWrap: false);
        _txtHl7 = MakeTextPane("txtHl7", "HL7 output preview", ScrollBars.Both, wordWrap: false);

        _splitRight = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        _splitRight.Panel1.Controls.Add(_txtDetails);
        _splitRight.Panel1.Controls.Add(MakeHeading("Case Details:"));

        _splitBottom = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        _splitBottom.Panel1.Controls.Add(_txtOriginal);
        _splitBottom.Panel1.Controls.Add(MakeHeading("Original Text:"));
        _splitBottom.Panel2.Controls.Add(_txtHl7);
        _splitBottom.Panel2.Controls.Add(MakeHeading("HL7 Output Preview:"));

        _splitRight.Panel2.Controls.Add(_splitBottom);
        _splitMain.Panel2.Controls.Add(_splitRight);

        Controls.Add(_splitMain);
        Controls.Add(topPanel);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        // Set once the form has its final, DPI-scaled size; the user can drag
        // the splitters from there.
        SetSplitter(_splitMain, 0.58);
        SetSplitter(_splitRight, 0.34);
        SetSplitter(_splitBottom, 0.5);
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

    private static TextBox MakeTextPane(string name, string accessibleName, ScrollBars scrollBars, bool wordWrap) => new()
    {
        Name = name,
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = scrollBars,
        WordWrap = wordWrap,
        Font = new Font("Consolas", 9),
        BackColor = SystemColors.Window,
        AccessibleName = accessibleName
    };

    private void OnBrowse()
    {
        using var ofd = new OpenFileDialog
        {
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            Title = "Select Input Pathology Text File"
        };

        var current = _txtInput.Text.Trim();
        if (current.Length > 0 && Directory.Exists(Path.GetDirectoryName(current)))
            ofd.InitialDirectory = Path.GetDirectoryName(current);

        if (ofd.ShowDialog(this) != DialogResult.OK) return;

        _txtInput.Text = ofd.FileName;
        LoadNewFile();
    }

    private void LoadAndPreview()
    {
        var inputPath = _txtInput.Text.Trim().Trim('"');
        var facilityName = _cmbFacility.SelectedItem?.ToString();
        if (inputPath.Length == 0 || facilityName == null) return;

        if (!File.Exists(inputPath))
        {
            ClearPreview();
            SetStatus("Input file not found", StatusBad);
            MessageBox.Show(this, $"Input file not found: {inputPath}", "File Not Found",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        SetStatus("Loading...", StatusBusy);
        Cursor = Cursors.WaitCursor;
        _lblStatus.Refresh();

        try
        {
            var preview = _convertTxtService.ParseCases(inputPath, facilityName);
            _preview = preview;
            _hasUnsavedEdits = false;
            PopulateGrid(preview);
            UpdateStatus();
        }
        catch (Exception ex)
        {
            _logger.LogError("Text converter load failed", "CONVERT", ex);
            ClearPreview();
            SetStatus("Load failed", StatusBad);
            MessageBox.Show(this, $"Error loading file: {ex.Message}", "Load Error",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    /// <summary>Sets the status line and the Convert button from the cases as they now stand.</summary>
    private void UpdateStatus()
    {
        if (_preview == null) return;

        int total = _preview.Cases.Count;
        int incomplete = _preview.Cases.Count(c => c.MissingFields.Count > 0);
        int edited = _preview.Cases.Count(c => c.EditedFields.Count > 0);
        string notes = (edited > 0 ? $" {edited} edited by hand." : "")
            + (_facilityDetected ? $" {_preview.FacilityName} detected from the file name." : "");

        _btnConvert.Enabled = total > 0;
        if (total == 0)
            SetStatus($"No cases found. Check that {_preview.FacilityName} is the right facility for this file.", StatusBad);
        else if (incomplete > 0)
            SetStatus($"{Plural(total, "case")} found, {incomplete} with missing fields. Review before converting.{notes}", StatusWarn);
        else
            SetStatus($"Ready: {Plural(total, "case")} found.{notes}", StatusGood);
    }

    private void PopulateGrid(PathologyTextPreview preview)
    {
        _gridCases.Rows.Clear();
        ClearPanes();

        foreach (var c in preview.Cases)
        {
            int index = _gridCases.Rows.Add();
            var row = _gridCases.Rows[index];
            row.Tag = c;
            row.Cells["CaseNum"].Value = c.CaseNumber;
            row.Cells["TextLines"].Value = c.TextLines.Count;
            RenderRow(row, c);
        }

        if (_gridCases.Rows.Count > 0)
        {
            _gridCases.CurrentCell = _gridCases.Rows[0].Cells[0];
            ShowSelectedCase();
        }
    }

    /// <summary>
    /// Shows a case's editable fields in its row and marks each cell as
    /// missing (still empty), edited (changed by hand) or neither.
    /// </summary>
    private void RenderRow(DataGridViewRow row, PathologyTextCase c)
    {
        foreach (var (column, (field, _)) in EditableColumns)
        {
            var cell = row.Cells[column];
            var value = c.GetField(field);

            // A name counts as missing when either half is, so the cell is
            // flagged even though the other half still shows.
            bool missing = field == PathologyTextField.PatientName
                ? c.NameLast.Length == 0 || c.NameFirst.Length == 0
                : string.IsNullOrWhiteSpace(value);
            bool edited = c.IsEdited(field);

            cell.Value = string.IsNullOrWhiteSpace(value) ? MissingText : value;
            cell.ErrorText = "";
            cell.Style = new DataGridViewCellStyle();

            if (missing)
            {
                cell.Style.BackColor = MissingBackColor;
                cell.Style.SelectionBackColor = MissingSelectedBackColor;
                cell.ToolTipText = edited
                    ? $"Still incomplete. The parser found: {OrNothing(c.GetParsedValue(field))}"
                    : "The facility parser did not find this field. Double-click to enter it.";
            }
            else if (edited)
            {
                // Bold as well as tinted, so an edit does not rely on colour alone.
                cell.Style.BackColor = EditedBackColor;
                cell.Style.SelectionBackColor = EditedSelectedBackColor;
                cell.Style.Font = _editedFont ??= new Font(_gridCases.Font, FontStyle.Bold);
                cell.ToolTipText = $"Edited by hand. The parser found: {OrNothing(c.GetParsedValue(field))}";
            }
            else
            {
                cell.ToolTipText = "";
            }
        }
    }

    private static string OrNothing(string value) =>
        string.IsNullOrWhiteSpace(value) ? "nothing" : value;

    private void OnCellValidating(object? sender, DataGridViewCellValidatingEventArgs e)
    {
        if (!_gridCases.IsCurrentCellInEditMode) return;
        if (!EditableColumns.TryGetValue(_gridCases.Columns[e.ColumnIndex].Name, out var column)) return;

        var problem = _convertTxtService.ValidateEdit(column.Field, EnteredText(e.FormattedValue));
        if (problem == null) return;

        // Keeps the cell in edit mode; Esc abandons the correction.
        e.Cancel = true;
        _gridCases.Rows[e.RowIndex].Cells[e.ColumnIndex].ErrorText = problem;
        SetStatus($"{column.Label}: {problem} Press Esc to cancel the edit.", StatusBad);
    }

    private void OnCellEndEdit(object? sender, DataGridViewCellEventArgs e)
    {
        var row = _gridCases.Rows[e.RowIndex];
        if (row.Tag is not PathologyTextCase c) return;
        if (!EditableColumns.TryGetValue(_gridCases.Columns[e.ColumnIndex].Name, out var column)) return;

        var entered = EnteredText(row.Cells[e.ColumnIndex].Value);
        if (entered != c.GetField(column.Field) && _convertTxtService.ValidateEdit(column.Field, entered) == null)
        {
            _convertTxtService.ApplyEdit(c, column.Field, entered);
            _hasUnsavedEdits = true;
        }

        RenderRow(row, c);
        UpdateStatus();
        ShowSelectedCase();
    }

    private static string EnteredText(object? cellValue)
    {
        var text = (cellValue?.ToString() ?? "").Trim();
        return text == MissingText ? "" : text;
    }

    /// <summary>
    /// Asks before corrections that have not been written to a file are
    /// thrown away. True when there are none or the user agrees.
    /// </summary>
    private bool ConfirmDiscardEdits()
    {
        if (!_hasUnsavedEdits || _preview == null) return true;

        int edited = _preview.Cases.Count(c => c.EditedFields.Count > 0);
        if (edited == 0) return true;

        var answer = MessageBox.Show(this,
            $"{Plural(edited, "case")} edited by hand in {Path.GetFileName(_preview.InputPath)} "
            + $"{(edited == 1 ? "has" : "have")} not been converted.\n\nDiscard the edits?",
            "Discard Edits", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        return answer == DialogResult.Yes;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!ConfirmDiscardEdits())
            e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _editedFont?.Dispose();
        base.Dispose(disposing);
    }

    private void ShowSelectedCase()
    {
        // SelectedRows, not CurrentRow: SelectionChanged is raised before the
        // grid moves its current row, so CurrentRow is still the previous case.
        var selected = _gridCases.SelectedRows.Count > 0 ? _gridCases.SelectedRows[0] : null;
        if (_preview == null || selected?.Tag is not PathologyTextCase c)
        {
            ClearPanes();
            return;
        }

        var missing = c.MissingFields;
        var details = new StringBuilder();
        details.AppendLine($"Case Number: {c.CaseNumber}");
        details.AppendLine();
        details.AppendLine("Patient Information:");
        details.AppendLine($"  Name: {c.PatientName}");
        details.AppendLine($"  MRN: {c.MedicalRecordNumber}");
        details.AppendLine($"  DOB: {c.BirthDate}");
        details.AppendLine($"  Sex: {c.Sex}");
        details.AppendLine();
        details.AppendLine("Case Information:");
        details.AppendLine($"  Path Report ID: {c.PathReportID}");
        details.AppendLine($"  Specimen Date: {c.SpecimenDate}");
        details.AppendLine($"  Text Lines: {c.TextLines.Count}");
        details.AppendLine($"  Missing Fields: {(missing.Count == 0 ? "none" : string.Join(", ", missing))}");
        foreach (var (field, label) in EditableColumns.Values)
        {
            if (c.IsEdited(field))
                details.AppendLine($"  Edited: {label} (parser found: {OrNothing(c.GetParsedValue(field))})");
        }
        details.AppendLine();
        details.AppendLine($"Facility: {_preview.FacilityName}");
        details.AppendLine($"  Facility Number: {_preview.FacilityNumber}");
        details.Append($"  CLIA: {_preview.Clia}");

        _txtDetails.Text = details.ToString();
        _txtOriginal.Text = string.Join(Environment.NewLine, c.TextLines);
        _txtHl7.Text = string.Join(Environment.NewLine, _convertTxtService.BuildHl7Segments(_preview, c));
    }

    private void OnConvert()
    {
        if (_preview == null || _preview.Cases.Count == 0)
        {
            MessageBox.Show(this, "No file loaded. Please select a file first.", "No Data",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var preview = _preview;
        using var sfd = new SaveFileDialog
        {
            Filter = "HL7 files (*.hl7)|*.hl7|All files (*.*)|*.*",
            Title = "Save HL7 Output File",
            FileName = $"{Path.GetFileNameWithoutExtension(preview.InputPath)}_{preview.FacilityNumber}.hl7",
            InitialDirectory = Path.GetDirectoryName(preview.InputPath) ?? ""
        };

        if (sfd.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            SetStatus("Converting...", StatusBusy);
            Cursor = Cursors.WaitCursor;
            _lblStatus.Refresh();

            // Written from the cases on screen, not from a second parse, so
            // the file holds exactly what was reviewed.
            _convertTxtService.WriteHl7(preview, sfd.FileName);
            _hasUnsavedEdits = false;

            int total = preview.Cases.Count;
            int edited = preview.Cases.Count(c => c.EditedFields.Count > 0);
            _logger.Log("INFO", $"Converted {total} {preview.FacilityName} cases to HL7 ({edited} edited by hand): {sfd.FileName}", "CONVERT");
            SetStatus($"Conversion complete: {Plural(total, "case")} written to HL7", StatusGood);
            Cursor = Cursors.Default;

            var answer = MessageBox.Show(this,
                $"Text conversion complete.\n\nCases processed: {total}\nOutput file: {sfd.FileName}\n\nOpen the output file location?",
                "Conversion Complete", MessageBoxButtons.YesNo, MessageBoxIcon.Information);

            if (answer == DialogResult.Yes)
                Process.Start("explorer.exe", $"/select,\"{sfd.FileName}\"");
        }
        catch (Exception ex)
        {
            _logger.LogError("Text to HL7 conversion failed", "CONVERT", ex);
            SetStatus("Conversion failed", StatusBad);
            MessageBox.Show(this, $"Error during conversion: {ex.Message}", "Conversion Error",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    private void ClearPreview()
    {
        _preview = null;
        _hasUnsavedEdits = false;
        _gridCases.Rows.Clear();
        ClearPanes();
        _btnConvert.Enabled = false;
    }

    private void ClearPanes()
    {
        _txtDetails.Clear();
        _txtOriginal.Clear();
        _txtHl7.Clear();
    }

    private void SetStatus(string text, Color color)
    {
        _lblStatus.ForeColor = color;
        _lblStatus.Text = text;
    }

    private static string Plural(int count, string noun) =>
        count == 1 ? $"{count} {noun}" : $"{count} {noun}s";
}
