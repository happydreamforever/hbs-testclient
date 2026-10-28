using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hbs.Core.Protocol;
using Hbs.Core.Scenarios;

namespace Hbs.TestClient
{
    /// <summary>Reusable scenario definitions and independent, authenticated per-account runs.</summary>
    public sealed class ScenariosPanel : Panel, IUiTick
    {
        private readonly Action<string> _log;
        private readonly ToolTip _tips = new ToolTip { AutoPopDelay = 15000 };
        private readonly TabControl _views = new TabControl { Dock = DockStyle.Fill };
        private readonly ComboBox _scenarioChoice = Choice();
        private readonly TreeView _tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.FixedSingle };
        private readonly TextBox _stepName = Input();
        private readonly Label _stepKind = new Label { AutoSize = true, Tag = "muted" };
        private readonly ComboBox _templateChoice = Choice();
        private readonly TextBox _messageId = Input("10108"), _messageVersion = Input("1"), _expectedReply = Input("20108"), _timeoutMs = Input("3000");
        private readonly DataGridView _fields = Grid();
        private readonly TextBox _fieldValue = new TextBox { Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
        private readonly TextBox _delayMs = Input("1000"), _repeatCount = Input("20"), _durationMs = Input("30000");
        private readonly ComboBox _loopMode = Choice();
        private readonly Label _designerError = ErrorLabel();
        private readonly Label _runnerError = ErrorLabel();
        private readonly Label _runSummary = new Label { AutoSize = true, Dock = DockStyle.Fill, Tag = "muted", Text = "Import accounts or enter existing player credentials. Login runs once per user before the first block." };
        private readonly DataGridView _accounts = Grid();
        private readonly TextBox _host = Input("127.0.0.1"), _port = Input("9339"), _concurrency = Input("4"), _ramp = Input("4"), _maxSteps = Input("100000");
        private readonly ComboBox _transport = Choice();
        private readonly TlsUiSettings _tlsSettings = new TlsUiSettings();
        private readonly Button _tlsButton;
        private readonly Button _runButton, _stopButton, _stopUserButton, _importButton, _addAccountButton, _removeAccountButton, _csvButton;
        private readonly CheckBox _showTokens = new CheckBox { Text = "Show tokens", AutoSize = true, Margin = new Padding(6, 7, 6, 0) };
        private readonly Label _csvLabel = new Label { AutoSize = true, Tag = "muted", Text = "CSV: off", Margin = new Padding(6, 8, 0, 0) };
        private readonly List<MessageTemplate> _templates = TemplateFactory.CreateBuiltins().Where(t => t.Identifier != 10100 && t.Identifier != 10101).ToList();
        private const int MaxProgressUsersPerTick = 200;
        private readonly ConcurrentDictionary<int, ScenarioRunEvent> _pendingEvents = new ConcurrentDictionary<int, ScenarioRunEvent>();
        private readonly ConcurrentQueue<int> _pendingKeys = new ConcurrentQueue<int>();
        private readonly object _progressLock = new object();
        private int _progressGeneration;
        private readonly Dictionary<int, DataGridViewRow> _runRows = new Dictionary<int, DataGridViewRow>();
        private readonly Dictionary<long, DataGridViewRow> _playerRows = new Dictionary<long, DataGridViewRow>();
        private Control _designer, _runSettings, _editor, _sendEditor, _delayEditor, _loopEditor;
        private ScenarioProject _project;
        private ScenarioDefinition _selectedScenario;
        private ScenarioStep _selectedStep;
        private int _scenarioIndex, _tokenEditingRow = -1;
        private DataGridViewRow _activeFieldRow;
        private bool _loading, _fieldLoading, _running;
        private volatile bool _shutdown;
        private CancellationTokenSource _runCancellation;
        private Dictionary<long, CancellationTokenSource> _userCancellations;
        private string _csvPath;
        private ScenarioRunResult _lastRunResult;

        public ScenariosPanel(Action<string> log)
        {
            _log = log;
            DoubleBuffered = true;
            AutoScroll = false;
            _tlsButton = Button("TLS settings…", delegate { TlsSettingsDialog.Edit(this, _tlsSettings); });
            _runButton = Button("Run enabled users", delegate { StartRun(); }, "primary");
            _stopButton = Button("Stop all", delegate { StopAll(); }, "danger");
            _stopUserButton = Button("Stop selected user", delegate { StopSelectedUser(); });
            _importButton = Button("Import CSV…", delegate { ImportAccountsFile(); });
            _addAccountButton = Button("Add account", delegate { AddAccount(); });
            _removeAccountButton = Button("Remove account", delegate { RemoveAccount(); });
            _csvButton = Button("Event CSV…", delegate { ChooseCsv(); });
            _project = ScenarioCodec.CreateExample();
            _views.TabPages.Add(BuildDesigner());
            _views.TabPages.Add(BuildRunner());
            Controls.Add(_views);
            UiTheme.Apply(this);
            RefreshScenarios(0);
            UpdateRunControls();
        }

        private TabPage BuildDesigner()
        {
            TabPage page = new TabPage("Designer") { Padding = new Padding(6) };
            TableLayoutPanel root = SurfaceLayout(1, 3);
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            FlowLayoutPanel toolbar = Flow();
            toolbar.Controls.Add(new Label { Text = "Scenario", AutoSize = true, Margin = new Padding(0, 8, 6, 0) });
            _scenarioChoice.Width = 215;
            _scenarioChoice.Dock = DockStyle.None;
            toolbar.Controls.Add(_scenarioChoice);
            toolbar.Controls.Add(Button("New", delegate { AskScenarioName("New scenario", null, AddScenario); }));
            toolbar.Controls.Add(Button("Rename", delegate { if (_selectedScenario != null) AskScenarioName("Rename scenario", _selectedScenario.Name, RenameScenario); }));
            toolbar.Controls.Add(Button("Duplicate", delegate { if (_selectedScenario != null) AskScenarioName("Duplicate scenario", _selectedScenario.Name + " copy", DuplicateScenario); }));
            toolbar.Controls.Add(Button("Delete", delegate { TryDesigner(DeleteScenario); }));
            toolbar.Controls.Add(Button("Load JSON…", delegate { LoadFile(); }));
            toolbar.Controls.Add(Button("Save JSON…", delegate { SaveFile(); }));
            toolbar.Controls.Add(Button("Validate", delegate { TryDesigner(delegate { ScenarioCodec.Validate(SnapshotProject()); _designerError.Text = "Definitions are valid."; }); }));
            root.Controls.Add(toolbar, 0, 0);
            root.Controls.Add(_designerError, 0, 1);
            SplitContainer split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, Size = new Size(1120, 560), SplitterDistance = 330, Panel1MinSize = 265, Panel2MinSize = 390, SplitterWidth = 7 };
            TableLayoutPanel blocks = SurfaceLayout(1, 3);
            blocks.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            blocks.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            blocks.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            blocks.Controls.Add(new Label { Text = "Blocks · select a loop to add children", AutoSize = true, Dock = DockStyle.Fill, Tag = "muted", Margin = new Padding(0, 0, 0, 5) }, 0, 0);
            blocks.Controls.Add(_tree, 0, 1);
            TableLayoutPanel tools = AutoGrid(3);
            AddTool(tools, "Add Send", delegate { AddStep(ScenarioStepKind.Send); }, 0);
            AddTool(tools, "Add Delay", delegate { AddStep(ScenarioStepKind.Delay); }, 1);
            AddTool(tools, "Add Loop", delegate { AddStep(ScenarioStepKind.Loop); }, 2);
            AddTool(tools, "Duplicate", DuplicateStep, 3);
            AddTool(tools, "Remove", RemoveStep, 4);
            AddTool(tools, "Move up", delegate { MoveStep(-1); }, 5);
            AddTool(tools, "Move down", delegate { MoveStep(1); }, 6);
            AddTool(tools, "Into loop", IndentStep, 7);
            AddTool(tools, "Out of loop", OutdentStep, 8);
            blocks.Controls.Add(tools, 0, 2);
            split.Panel1.Controls.Add(blocks);
            _editor = BuildEditor();
            split.Panel2.Controls.Add(_editor);
            root.Controls.Add(split, 0, 2);
            page.Controls.Add(root);
            _designer = root;
            _scenarioChoice.SelectedIndexChanged += ScenarioSelectionChanged;
            _tree.BeforeSelect += delegate(object sender, TreeViewCancelEventArgs e) { if (!_loading && !CommitEditor()) e.Cancel = true; };
            _tree.AfterSelect += delegate { if (!_loading) LoadStep(_tree.SelectedNode == null ? null : _tree.SelectedNode.Tag as ScenarioStep); };
            return page;
        }

        private Control BuildEditor()
        {
            TableLayoutPanel editor = SurfaceLayout(1, 3);
            editor.Padding = new Padding(8, 0, 0, 0);
            editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            editor.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            TableLayoutPanel name = AutoGrid(2);
            name.ColumnStyles.Clear(); name.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); name.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            name.Controls.Add(Field("Block name", _stepName), 0, 0);
            _stepKind.Margin = new Padding(8, 22, 0, 0);
            name.Controls.Add(_stepKind, 1, 0);
            editor.Controls.Add(name, 0, 0);
            editor.Controls.Add(new Label { Text = "Variables: ${playerId}, ${iteration}, ${userIndex}. Login/handshake are automatic.", AutoSize = true, Tag = "muted", Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 8) }, 0, 1);
            Panel bodies = new Panel { Dock = DockStyle.Fill };
            _sendEditor = BuildSendEditor();
            _delayEditor = BuildDelayEditor();
            _loopEditor = BuildLoopEditor();
            bodies.Controls.Add(_sendEditor); bodies.Controls.Add(_delayEditor); bodies.Controls.Add(_loopEditor);
            editor.Controls.Add(bodies, 0, 2);
            return editor;
        }

        private Control BuildSendEditor()
        {
            TableLayoutPanel body = SurfaceLayout(1, 5);
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
            TableLayoutPanel template = AutoGrid(2);
            template.ColumnStyles.Clear(); template.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); template.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            foreach (MessageTemplate item in _templates) _templateChoice.Items.Add(item.ToString());
            _templateChoice.SelectedIndex = 0;
            template.Controls.Add(Field("Typed template", _templateChoice), 0, 0);
            Button apply = Button("Use template", delegate { ApplyTemplate(); });
            apply.Margin = new Padding(6, 19, 0, 0);
            template.Controls.Add(apply, 1, 0);
            body.Controls.Add(template, 0, 0);
            TableLayoutPanel header = AutoGrid(4);
            header.Controls.Add(Field("Message ID", _messageId), 0, 0);
            header.Controls.Add(Field("Version", _messageVersion), 1, 0);
            header.Controls.Add(Field("Reply ID (0 = none)", _expectedReply), 2, 0);
            header.Controls.Add(Field("Timeout ms", _timeoutMs), 3, 0);
            body.Controls.Add(header, 0, 1);
            _fields.AllowUserToAddRows = true;
            _fields.AllowUserToDeleteRows = true;
            _fields.Columns.Add(new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "Field", Width = 150 });
            DataGridViewComboBoxColumn type = new DataGridViewComboBoxColumn { Name = "Type", HeaderText = "Type", Width = 100, FlatStyle = FlatStyle.Flat };
            type.Items.AddRange(Enum.GetNames(typeof(FieldType)));
            _fields.Columns.Add(type);
            _fields.Columns.Add(new DataGridViewTextBoxColumn { Name = "Value", HeaderText = "Value", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 150 });
            _fields.DefaultValuesNeeded += delegate(object sender, DataGridViewRowEventArgs e) { e.Row.Cells["Type"].Value = FieldType.String.ToString(); };
            _fields.DataError += delegate(object sender, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; _designerError.Text = "Choose a valid field type."; };
            _fields.SelectionChanged += delegate { LoadFieldValue(); };
            _fields.CellValueChanged += delegate { if (!_fieldLoading) LoadFieldValue(); };
            body.Controls.Add(_fields, 0, 2);
            TableLayoutPanel valueBar = AutoGrid(2);
            valueBar.ColumnStyles.Clear(); valueBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); valueBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            valueBar.Controls.Add(new Label { Text = "Selected field value (multiline supported)", AutoSize = true, Tag = "muted", Margin = new Padding(0, 6, 0, 2) }, 0, 0);
            valueBar.Controls.Add(Button("Remove field", delegate { if (_fields.CurrentRow != null && !_fields.CurrentRow.IsNewRow) _fields.Rows.Remove(_fields.CurrentRow); }), 1, 0);
            body.Controls.Add(valueBar, 0, 3);
            _fieldValue.TextChanged += delegate
            {
                if (_loading || _fieldLoading || _activeFieldRow == null || _activeFieldRow.IsNewRow) return;
                _fieldLoading = true;
                try { _activeFieldRow.Cells["Value"].Value = _fieldValue.Text; }
                finally { _fieldLoading = false; }
            };
            body.Controls.Add(_fieldValue, 0, 4);
            return body;
        }

        private Control BuildDelayEditor()
        {
            TableLayoutPanel body = AutoGrid(1); body.Dock = DockStyle.Fill;
            body.Controls.Add(Field("Wait duration in milliseconds", _delayMs), 0, 0);
            body.Controls.Add(new Label { Text = "The delay is cancellable. No message is sent during this block.", AutoSize = true, Tag = "muted", Margin = new Padding(0, 12, 0, 0) }, 0, 1);
            return body;
        }

        private Control BuildLoopEditor()
        {
            TableLayoutPanel body = AutoGrid(1); body.Dock = DockStyle.Fill;
            _loopMode.Items.AddRange(new object[] { "Repeat count", "Duration in milliseconds" });
            _loopMode.SelectedIndex = 0;
            body.Controls.Add(Field("Loop mode", _loopMode), 0, 0);
            body.Controls.Add(Field("Repeat count", _repeatCount), 0, 1);
            body.Controls.Add(Field("Duration ms", _durationMs), 0, 2);
            body.Controls.Add(new Label { Text = "Select this Loop in the tree and add Send, Delay or another Loop. Timed loops finish the current iteration before stopping; Stop cancels an in-flight wait.", AutoSize = true, MaximumSize = new Size(650, 0), Tag = "muted", Margin = new Padding(0, 12, 0, 0) }, 0, 3);
            _loopMode.SelectedIndexChanged += delegate { _repeatCount.Enabled = _loopMode.SelectedIndex == 0; _durationMs.Enabled = _loopMode.SelectedIndex == 1; };
            return body;
        }

        private TabPage BuildRunner()
        {
            TabPage page = new TabPage("Run users") { Padding = new Padding(6) };
            TableLayoutPanel root = SurfaceLayout(1, 5);
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            TableLayoutPanel options = AutoGrid(7);
            options.ColumnStyles.Clear();
            foreach (float percent in new float[] { 24, 9, 14, 14, 12, 12, 15 }) options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, percent));
            _transport.Items.AddRange(new object[] { "Direct TCP", "TLS" }); _transport.SelectedIndex = 0;
            options.Controls.Add(Field("Host", _host), 0, 0);
            options.Controls.Add(Field("Port", _port), 1, 0);
            options.Controls.Add(Field("Transport", _transport), 2, 0);
            options.Controls.Add(Field("", _tlsButton), 3, 0);
            options.Controls.Add(Field("Concurrent", _concurrency), 4, 0);
            options.Controls.Add(Field("Ramp / second", _ramp), 5, 0);
            options.Controls.Add(Field("Max actions / user", _maxSteps), 6, 0);
            _transport.SelectedIndexChanged += delegate
            {
                if (_transport.SelectedIndex == 1 && _port.Text.Trim() == "9339") _port.Text = "19339";
                else if (_transport.SelectedIndex == 0 && _port.Text.Trim() == "19339") _port.Text = "9339";
                UpdateRunControls();
            };
            _runSettings = options;
            root.Controls.Add(options, 0, 0);
            FlowLayoutPanel actions = Flow();
            actions.Controls.AddRange(new Control[] { _importButton, _addAccountButton, _removeAccountButton, _runButton, _stopUserButton, _stopButton, _csvButton, _showTokens, _csvLabel });
            _tips.SetToolTip(_csvButton, "Optional CSV records every scenario event. Definition JSON never includes account credentials.");
            root.Controls.Add(actions, 0, 1);
            root.Controls.Add(_runnerError, 0, 2);
            root.Controls.Add(_runSummary, 0, 3);
            ConfigureAccounts();
            root.Controls.Add(_accounts, 0, 4);
            page.Controls.Add(root);
            return page;
        }

        private void ConfigureAccounts()
        {
            _accounts.AllowUserToAddRows = true;
            _accounts.AllowUserToDeleteRows = true;
            _accounts.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Enabled", HeaderText = "Run", Width = 40 });
            _accounts.Columns.Add(new DataGridViewTextBoxColumn { Name = "PlayerId", HeaderText = "Player ID", Width = 85 });
            _accounts.Columns.Add(new DataGridViewTextBoxColumn { Name = "Token", HeaderText = "Token", Width = 95 });
            _accounts.Columns.Add(new DataGridViewComboBoxColumn { Name = "Scenario", HeaderText = "Scenario", Width = 145, FlatStyle = FlatStyle.Flat });
            foreach (string name in new[] { "State", "Step", "Sent", "Done", "Loops", "Timeouts", "Latency", "Detail" })
                _accounts.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = name, Width = name == "Step" ? 180 : name == "Detail" ? 200 : name == "State" ? 95 : 60, ReadOnly = true, AutoSizeMode = name == "Detail" ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None, MinimumWidth = name == "Detail" ? 160 : 30 });
            _accounts.CurrentCellDirtyStateChanged += delegate
            {
                if (_accounts.IsCurrentCellDirty && _accounts.CurrentCell is DataGridViewCheckBoxCell)
                    _accounts.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _accounts.DefaultValuesNeeded += delegate(object sender, DataGridViewRowEventArgs e) { e.Row.Cells["Enabled"].Value = true; e.Row.Cells["Scenario"].Value = DefaultScenarioName(); };
            _accounts.DataError += delegate(object sender, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; _runnerError.Text = "Choose an existing scenario for the account."; };
            _accounts.CellBeginEdit += delegate(object sender, DataGridViewCellCancelEventArgs e) { _tokenEditingRow = e.ColumnIndex == _accounts.Columns["Token"].Index ? e.RowIndex : -1; };
            _accounts.CellEndEdit += delegate { _tokenEditingRow = -1; _accounts.InvalidateColumn(_accounts.Columns["Token"].Index); };
            _accounts.CellFormatting += delegate(object sender, DataGridViewCellFormattingEventArgs e)
            {
                if (e.ColumnIndex == _accounts.Columns["Token"].Index && !_showTokens.Checked && e.RowIndex != _tokenEditingRow && e.Value != null && e.Value.ToString().Length > 0)
                { e.Value = "••••••••"; e.FormattingApplied = true; }
            };
            _accounts.EditingControlShowing += delegate(object sender, DataGridViewEditingControlShowingEventArgs e)
            {
                TextBox input = e.Control as TextBox;
                if (input != null) input.UseSystemPasswordChar = _accounts.CurrentCell != null && _accounts.CurrentCell.OwningColumn.Name == "Token" && !_showTokens.Checked;
            };
            _showTokens.CheckedChanged += delegate { _accounts.InvalidateColumn(_accounts.Columns["Token"].Index); };
        }

        private void ScenarioSelectionChanged(object sender, EventArgs e)
        {
            if (_loading) return;
            if (!CommitEditor())
            {
                _loading = true; _scenarioChoice.SelectedIndex = _scenarioIndex; _loading = false;
                return;
            }
            _scenarioIndex = _scenarioChoice.SelectedIndex;
            _selectedScenario = _scenarioIndex < 0 ? null : _project.Scenarios[_scenarioIndex];
            RefreshTree(null);
        }

        private void RefreshScenarios(int index)
        {
            _loading = true;
            _scenarioChoice.Items.Clear();
            foreach (ScenarioDefinition scenario in _project.Scenarios) _scenarioChoice.Items.Add(scenario.Name);
            _scenarioIndex = Math.Max(0, Math.Min(index, _project.Scenarios.Count - 1));
            _scenarioChoice.SelectedIndex = _project.Scenarios.Count == 0 ? -1 : _scenarioIndex;
            _selectedScenario = _project.Scenarios.Count == 0 ? null : _project.Scenarios[_scenarioIndex];
            _selectedStep = null;
            _loading = false;
            RefreshAccountScenarioChoices();
            RefreshTree(null);
        }

        private void RefreshTree(ScenarioStep selected)
        {
            bool previous = _loading; _loading = true;
            _tree.BeginUpdate();
            _tree.Nodes.Clear();
            TreeNode match = null;
            if (_selectedScenario != null) AddNodes(_tree.Nodes, _selectedScenario.Steps, selected, ref match);
            _tree.ExpandAll();
            _tree.SelectedNode = match ?? (_tree.Nodes.Count > 0 ? _tree.Nodes[0] : null);
            _tree.EndUpdate();
            _loading = previous;
            LoadStep(_tree.SelectedNode == null ? null : _tree.SelectedNode.Tag as ScenarioStep);
        }

        private static void AddNodes(TreeNodeCollection nodes, IList<ScenarioStep> steps, ScenarioStep selected, ref TreeNode match)
        {
            foreach (ScenarioStep step in steps)
            {
                TreeNode node = new TreeNode(StepText(step)) { Tag = step };
                nodes.Add(node);
                if (object.ReferenceEquals(step, selected)) match = node;
                if (step.Kind == ScenarioStepKind.Loop) AddNodes(node.Nodes, step.Children, selected, ref match);
            }
        }

        private static string StepText(ScenarioStep step)
        {
            string detail = step.Kind == ScenarioStepKind.Send ? " · " + step.MessageId : step.Kind == ScenarioStepKind.Delay ? " · " + step.DelayMs + " ms" : step.DurationMs > 0 ? " · " + step.DurationMs + " ms" : " × " + step.RepeatCount;
            return step.Kind + ": " + step.Name + detail;
        }

        private void LoadStep(ScenarioStep step)
        {
            bool previous = _loading; _loading = true;
            _selectedStep = step;
            _editor.Enabled = step != null && !_running;
            _stepName.Text = step == null ? string.Empty : step.Name;
            _stepKind.Text = step == null ? "Select or add a block" : step.Kind.ToString();
            _sendEditor.Visible = step != null && step.Kind == ScenarioStepKind.Send;
            _delayEditor.Visible = step != null && step.Kind == ScenarioStepKind.Delay;
            _loopEditor.Visible = step != null && step.Kind == ScenarioStepKind.Loop;
            _fields.Rows.Clear();
            _activeFieldRow = null;
            _fieldValue.Clear();
            if (step != null)
            {
                _messageId.Text = step.MessageId.ToString(CultureInfo.InvariantCulture);
                _messageVersion.Text = step.Version.ToString(CultureInfo.InvariantCulture);
                _expectedReply.Text = step.ExpectedReplyId.ToString(CultureInfo.InvariantCulture);
                _timeoutMs.Text = step.TimeoutMs.ToString(CultureInfo.InvariantCulture);
                _delayMs.Text = step.DelayMs.ToString(CultureInfo.InvariantCulture);
                _repeatCount.Text = step.RepeatCount.ToString(CultureInfo.InvariantCulture);
                _durationMs.Text = (step.DurationMs > 0 ? step.DurationMs : 30000).ToString(CultureInfo.InvariantCulture);
                _loopMode.SelectedIndex = step.DurationMs > 0 ? 1 : 0;
                _repeatCount.Enabled = step.DurationMs == 0;
                _durationMs.Enabled = step.DurationMs > 0;
                foreach (MessageField field in step.Fields) _fields.Rows.Add(field.Name, field.Type.ToString(), field.TextValue);
            }
            _loading = previous;
            LoadFieldValue();
        }

        private void LoadFieldValue()
        {
            if (_loading || _fieldLoading) return;
            _fieldLoading = true;
            try
            {
                _activeFieldRow = _fields.CurrentRow;
                _fieldValue.Enabled = _activeFieldRow != null && !_activeFieldRow.IsNewRow;
                _fieldValue.Text = _activeFieldRow == null || _activeFieldRow.IsNewRow ? string.Empty : Convert.ToString(_activeFieldRow.Cells["Value"].Value, CultureInfo.InvariantCulture);
            }
            finally { _fieldLoading = false; }
        }

        private bool CommitEditor()
        {
            if (_loading || _selectedStep == null) return true;
            try
            {
                _fields.EndEdit();
                string name = _stepName.Text.Trim();
                if (name.Length == 0) throw new FormatException("Enter a block name before changing the selection.");
                int id = 0, version = 1, reply = 0, timeout = 3000, delay = 0, count = 1, duration = 0;
                List<MessageField> fields = new List<MessageField>();
                if (_selectedStep.Kind == ScenarioStepKind.Send)
                {
                    id = Number(_messageId, "Message ID", 1, 65535);
                    if (id == 10100 || id == 10101) throw new FormatException("Handshake and authentication run automatically. Use gameplay message blocks.");
                    version = Number(_messageVersion, "Version", 0, 65535);
                    reply = Number(_expectedReply, "Expected reply ID", 0, 65535);
                    timeout = Number(_timeoutMs, "Reply timeout", 1, int.MaxValue);
                    foreach (DataGridViewRow row in _fields.Rows)
                    {
                        if (row.IsNewRow) continue;
                        string fieldName = Convert.ToString(row.Cells["Name"].Value, CultureInfo.InvariantCulture).Trim();
                        string value = Convert.ToString(row.Cells["Value"].Value, CultureInfo.InvariantCulture);
                        string type = Convert.ToString(row.Cells["Type"].Value, CultureInfo.InvariantCulture);
                        if (fieldName.Length == 0 && value.Length == 0 && type.Length == 0) continue;
                        if (fieldName.Length == 0) throw new FormatException("Every payload field needs a name.");
                        FieldType parsed;
                        if (!Enum.TryParse(type, out parsed)) throw new FormatException("Choose a type for field " + fieldName + ".");
                        fields.Add(new MessageField(fieldName, parsed, value));
                    }
                }
                else if (_selectedStep.Kind == ScenarioStepKind.Delay) delay = Number(_delayMs, "Delay", 0, int.MaxValue);
                else if (_loopMode.SelectedIndex == 1) { duration = Number(_durationMs, "Loop duration", 1, int.MaxValue); count = 0; }
                else count = Number(_repeatCount, "Loop repeat count", 1, int.MaxValue);
                _selectedStep.Name = name;
                _selectedStep.MessageId = id; _selectedStep.Version = version;
                _selectedStep.ExpectedReplyId = reply; _selectedStep.TimeoutMs = timeout;
                _selectedStep.DelayMs = delay; _selectedStep.RepeatCount = count; _selectedStep.DurationMs = duration;
                _selectedStep.Fields = fields;
                if (_tree.SelectedNode != null && object.ReferenceEquals(_tree.SelectedNode.Tag, _selectedStep)) _tree.SelectedNode.Text = StepText(_selectedStep);
                _designerError.Text = string.Empty;
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is InvalidOperationException)
            { _designerError.Text = ex.Message; return false; }
        }

        private void ApplyTemplate()
        {
            if (_selectedStep == null || _selectedStep.Kind != ScenarioStepKind.Send || _templateChoice.SelectedIndex < 0 || !CommitEditor()) return;
            MessageTemplate template = _templates[_templateChoice.SelectedIndex];
            _selectedStep.MessageId = template.Identifier;
            _selectedStep.Version = template.Version;
            _selectedStep.Fields = template.Fields.Select(f => new MessageField(f.Name, f.Type, f.TextValue)).ToList();
            _selectedStep.Name = template.Name;
            _selectedStep.ExpectedReplyId = template.Identifier == 10108 ? 20108 : template.Identifier == 14113 ? 24113 : template.Identifier == 14101 ? 24101 : 0;
            if (template.Identifier == 14113 && _selectedStep.Fields.Count > 0) _selectedStep.Fields[0].TextValue = "${playerId}";
            LoadStep(_selectedStep);
            if (_tree.SelectedNode != null) _tree.SelectedNode.Text = StepText(_selectedStep);
        }

        internal string GetProjectJson()
        {
            if (!CommitEditor()) throw new FormatException(_designerError.Text);
            return ScenarioCodec.Serialize(_project);
        }

        internal void LoadProjectJson(string json)
        {
            ScenarioProject replacement = ScenarioCodec.Deserialize(json);
            ScenarioCodec.Validate(replacement);
            _project = replacement;
            _designerError.Text = string.Empty;
            RefreshScenarios(0);
        }

        private ScenarioProject SnapshotProject() { return ScenarioCodec.Deserialize(GetProjectJson()); }

        internal void AddScenario(string name)
        {
            RequireScenarioName(name, null);
            if (!CommitEditor()) throw new FormatException(_designerError.Text);
            _project.Scenarios.Add(new ScenarioDefinition { Name = name.Trim() });
            RefreshScenarios(_project.Scenarios.Count - 1);
        }

        internal void RenameScenario(string name)
        {
            if (_selectedScenario == null) return;
            RequireScenarioName(name, _selectedScenario);
            if (!CommitEditor()) throw new FormatException(_designerError.Text);
            string old = _selectedScenario.Name;
            _selectedScenario.Name = name.Trim();
            foreach (DataGridViewRow row in _accounts.Rows)
                if (!row.IsNewRow && string.Equals(Convert.ToString(row.Cells["Scenario"].Value), old, StringComparison.Ordinal)) row.Cells["Scenario"].Value = name.Trim();
            RefreshScenarios(_scenarioIndex);
        }

        internal void DuplicateScenario(string name)
        {
            if (_selectedScenario == null) return;
            RequireScenarioName(name, null);
            if (!CommitEditor()) throw new FormatException(_designerError.Text);
            _project.Scenarios.Add(new ScenarioDefinition { Name = name.Trim(), Steps = _selectedScenario.Steps.Select(CloneStep).ToList() });
            RefreshScenarios(_project.Scenarios.Count - 1);
        }

        private void DeleteScenario()
        {
            if (_selectedScenario == null) return;
            if (_project.Scenarios.Count == 1) throw new InvalidOperationException("Keep at least one scenario. Remove its blocks to start over.");
            string deleted = _selectedScenario.Name;
            _project.Scenarios.Remove(_selectedScenario);
            string replacement = _project.Scenarios[0].Name;
            int reassigned = 0;
            foreach (DataGridViewRow row in _accounts.Rows)
                if (!row.IsNewRow && string.Equals(Convert.ToString(row.Cells["Scenario"].Value), deleted, StringComparison.Ordinal))
                { row.Cells["Scenario"].Value = replacement; reassigned++; }
            RefreshScenarios(Math.Min(_scenarioIndex, _project.Scenarios.Count - 1));
            if (reassigned > 0) _runnerError.Text = "Reassigned " + reassigned + " account(s) from the deleted scenario to " + replacement + ".";
        }

        private void RequireScenarioName(string name, ScenarioDefinition existing)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new FormatException("Enter a scenario name.");
            if (_project.Scenarios.Any(s => s != existing && string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))) throw new FormatException("Scenario names must be distinct.");
        }

        private void AddStep(ScenarioStepKind kind)
        {
            if (!CommitEditor() || _selectedScenario == null) return;
            ScenarioStep step = kind == ScenarioStepKind.Send ? new ScenarioStep { Name = "KeepAlive", Kind = kind, MessageId = 10108, ExpectedReplyId = 20108 } : kind == ScenarioStepKind.Delay ? new ScenarioStep { Name = "Wait", Kind = kind, DelayMs = 1000 } : new ScenarioStep { Name = "Repeat", Kind = kind, RepeatCount = 20 };
            if (_selectedStep != null && _selectedStep.Kind == ScenarioStepKind.Loop) _selectedStep.Children.Add(step);
            else
            {
                List<ScenarioStep> siblings; ScenarioStep parent;
                if (_selectedStep != null && FindStep(_selectedScenario.Steps, _selectedStep, null, out siblings, out parent)) siblings.Insert(siblings.IndexOf(_selectedStep) + 1, step);
                else _selectedScenario.Steps.Add(step);
            }
            RefreshTree(step);
        }

        private void DuplicateStep()
        {
            if (!CommitEditor() || _selectedStep == null) return;
            List<ScenarioStep> list; ScenarioStep parent;
            if (!FindStep(_selectedScenario.Steps, _selectedStep, null, out list, out parent)) return;
            ScenarioStep copy = CloneStep(_selectedStep); copy.Name += " copy";
            list.Insert(list.IndexOf(_selectedStep) + 1, copy); RefreshTree(copy);
        }

        private void RemoveStep()
        {
            if (_selectedStep == null) return;
            List<ScenarioStep> list; ScenarioStep parent;
            if (!FindStep(_selectedScenario.Steps, _selectedStep, null, out list, out parent)) return;
            list.Remove(_selectedStep); RefreshTree(parent);
        }

        private void MoveStep(int direction)
        {
            if (!CommitEditor() || _selectedStep == null) return;
            List<ScenarioStep> list; ScenarioStep parent;
            if (!FindStep(_selectedScenario.Steps, _selectedStep, null, out list, out parent)) return;
            int old = list.IndexOf(_selectedStep), next = old + direction;
            if (next < 0 || next >= list.Count) return;
            ScenarioStep step = _selectedStep; list.RemoveAt(old); list.Insert(next, step); RefreshTree(step);
        }

        private void IndentStep()
        {
            if (!CommitEditor() || _selectedStep == null) return;
            List<ScenarioStep> list; ScenarioStep parent;
            if (!FindStep(_selectedScenario.Steps, _selectedStep, null, out list, out parent)) return;
            int index = list.IndexOf(_selectedStep);
            if (index < 1 || list[index - 1].Kind != ScenarioStepKind.Loop) throw new InvalidOperationException("Move this block directly after a Loop, then choose Into loop.");
            ScenarioStep step = _selectedStep, loop = list[index - 1]; list.RemoveAt(index); loop.Children.Add(step); RefreshTree(step);
        }

        private void OutdentStep()
        {
            if (!CommitEditor() || _selectedStep == null) return;
            List<ScenarioStep> list; ScenarioStep parent;
            if (!FindStep(_selectedScenario.Steps, _selectedStep, null, out list, out parent) || parent == null) return;
            List<ScenarioStep> outer; ScenarioStep ignored;
            FindStep(_selectedScenario.Steps, parent, null, out outer, out ignored);
            ScenarioStep step = _selectedStep; list.Remove(step); outer.Insert(outer.IndexOf(parent) + 1, step); RefreshTree(step);
        }

        private static bool FindStep(List<ScenarioStep> list, ScenarioStep wanted, ScenarioStep parent, out List<ScenarioStep> found, out ScenarioStep foundParent)
        {
            if (list.Contains(wanted)) { found = list; foundParent = parent; return true; }
            foreach (ScenarioStep step in list)
                if (step.Kind == ScenarioStepKind.Loop && FindStep(step.Children, wanted, step, out found, out foundParent)) return true;
            found = null; foundParent = null; return false;
        }

        private static ScenarioStep CloneStep(ScenarioStep step)
        {
            return new ScenarioStep { Name = step.Name, Kind = step.Kind, MessageId = step.MessageId, Version = step.Version, ExpectedReplyId = step.ExpectedReplyId, TimeoutMs = step.TimeoutMs, DelayMs = step.DelayMs, RepeatCount = step.RepeatCount, DurationMs = step.DurationMs, Fields = step.Fields.Select(f => new MessageField(f.Name, f.Type, f.TextValue)).ToList(), Children = step.Children.Select(CloneStep).ToList() };
        }

        private void RefreshAccountScenarioChoices()
        {
            DataGridViewComboBoxColumn column = _accounts.Columns["Scenario"] as DataGridViewComboBoxColumn;
            if (column == null) return;
            List<string> names = _project.Scenarios.Select(s => s.Name).ToList();
            foreach (DataGridViewRow row in _accounts.Rows)
            {
                string old = Convert.ToString(row.Cells["Scenario"].Value);
                if (!row.IsNewRow && old.Length > 0 && !names.Contains(old)) names.Add(old);
            }
            column.Items.Clear(); foreach (string name in names) column.Items.Add(name);
        }

        private string DefaultScenarioName() { return _selectedScenario == null ? _project.Scenarios.First().Name : _selectedScenario.Name; }

        internal void ImportAccountsText(string text)
        {
            if (_running) throw new InvalidOperationException("Stop the current run before importing accounts.");
            if (!CommitEditor()) throw new FormatException(_designerError.Text);
            List<ScenarioAccount> imported = ScenarioCodec.ImportAccounts(text, DefaultScenarioName());
            ScenarioCodec.Validate(_project, imported);
            HashSet<long> ids = new HashSet<long>();
            foreach (DataGridViewRow row in _accounts.Rows)
            {
                long id;
                if (!row.IsNewRow && long.TryParse(Convert.ToString(row.Cells["PlayerId"].Value), out id)) ids.Add(id);
            }
            foreach (ScenarioAccount account in imported)
                if (!ids.Add(account.PlayerId)) throw new FormatException("Player " + account.PlayerId + " is already listed. Accounts must be distinct.");
            foreach (ScenarioAccount account in imported) AddAccountRow(account);
            _runnerError.Text = string.Empty;
        }

        private void AddAccountRow(ScenarioAccount account)
        { _accounts.Rows.Add(true, account.PlayerId.ToString(CultureInfo.InvariantCulture), account.Token, account.ScenarioName, "Ready"); }

        private void AddAccount() { _accounts.Rows.Add(true, string.Empty, string.Empty, DefaultScenarioName(), "Ready"); }
        private void RemoveAccount() { if (!_running && _accounts.CurrentRow != null && !_accounts.CurrentRow.IsNewRow) _accounts.Rows.Remove(_accounts.CurrentRow); }

        private List<ScenarioAccount> ReadAccounts(out List<DataGridViewRow> rows)
        {
            _accounts.EndEdit();
            rows = new List<DataGridViewRow>();
            List<ScenarioAccount> accounts = new List<ScenarioAccount>();
            foreach (DataGridViewRow row in _accounts.Rows)
            {
                if (row.IsNewRow || !Convert.ToBoolean(row.Cells["Enabled"].Value ?? false, CultureInfo.InvariantCulture)) continue;
                long id;
                if (!long.TryParse(Convert.ToString(row.Cells["PlayerId"].Value), NumberStyles.Integer, CultureInfo.InvariantCulture, out id) || id <= 0) throw new FormatException("Every enabled account needs a positive existing player ID.");
                accounts.Add(new ScenarioAccount { PlayerId = id, Token = Convert.ToString(row.Cells["Token"].Value), ScenarioName = Convert.ToString(row.Cells["Scenario"].Value) });
                rows.Add(row);
            }
            if (accounts.Count == 0) throw new FormatException("Enable at least one existing account to run.");
            return accounts;
        }

        private void StartRun()
        {
            if (_running || _shutdown) return;
            try
            {
                ScenarioProject project = SnapshotProject();
                List<DataGridViewRow> rows;
                List<ScenarioAccount> accounts = ReadAccounts(out rows);
                ScenarioCodec.Validate(project, accounts);
                ScenarioRunOptions options = ScenarioRunOptions.CreateDefault(_host.Text.Trim(), Number(_port, "Port", 1, 65535));
                if (options.Host.Length == 0) throw new FormatException("Enter the server host.");
                options.UseTls = _transport.SelectedIndex == 1;
                options.TlsServerName = options.UseTls ? _tlsSettings.ServerName : null;
                options.TlsCertificateSha256 = options.UseTls ? _tlsSettings.CertificateSha256 : null;
                options.MaxConcurrent = Number(_concurrency, "Concurrent users", 1, 100000);
                options.RampPerSecond = Number(_ramp, "Ramp per second", 0, 100000);
                options.MaxStepsPerUser = Number(_maxSteps, "Max actions per user", 1, int.MaxValue);
                options.CsvPath = _csvPath;
                Dictionary<long, CancellationTokenSource> users = accounts.ToDictionary(a => a.PlayerId, a => new CancellationTokenSource());
                options.UserCancellationTokens = users.ToDictionary(p => p.Key, p => p.Value.Token);
                CancellationTokenSource cancellation = new CancellationTokenSource();
                _runCancellation = cancellation; _userCancellations = users; _running = true; _lastRunResult = null;
                _runRows.Clear(); _playerRows.Clear();
                int progressGeneration = ResetProgress();
                for (int i = 0; i < accounts.Count; i++)
                {
                    _runRows[i] = rows[i]; _playerRows[accounts[i].PlayerId] = rows[i];
                    foreach (string column in new[] { "Step", "Sent", "Done", "Loops", "Timeouts", "Latency", "Detail" }) rows[i].Cells[column].Value = string.Empty;
                    rows[i].Cells["State"].Value = "Queued";
                }
                _runnerError.Text = string.Empty;
                _runSummary.Text = "Running " + accounts.Count + " users over " + (options.UseTls ? "TLS" : "Direct TCP") + ". Each user logs in once; progress is refreshed four times per second.";
                UpdateRunControls();
                _log("Scenarios: started " + accounts.Count + " users over " + (options.UseTls ? "TLS" : "Direct TCP") + ".");
                Task.Run(async delegate
                {
                    ScenarioRunResult result = null; string error = null;
                    try
                    {
                        result = await ScenarioRunner.RunAsync(project, accounts, options, e => QueueProgress(e, progressGeneration), cancellation.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
                    finally { cancellation.Dispose(); foreach (CancellationTokenSource user in users.Values) user.Dispose(); }
                    Post(delegate { CompleteRun(result, error); });
                });
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is InvalidOperationException)
            { _runnerError.Text = ex.Message; }
        }

        private void QueueProgress(ScenarioRunEvent progress, int generation)
        {
            // One queued key per user. Replacing the latest event never moves a
            // busy user ahead of other users already waiting in the FIFO.
            lock (_progressLock)
            {
                if (_shutdown || generation != _progressGeneration) return;
                bool enqueue = !_pendingEvents.ContainsKey(progress.UserIndex);
                _pendingEvents[progress.UserIndex] = progress;
                if (enqueue) _pendingKeys.Enqueue(progress.UserIndex);
            }
        }

        private int ResetProgress()
        {
            lock (_progressLock)
            {
                _progressGeneration++;
                _pendingEvents.Clear();
                int ignored;
                while (_pendingKeys.TryDequeue(out ignored)) { }
                return _progressGeneration;
            }
        }

        public void UiTick()
        {
            if (_shutdown || IsDisposed || Disposing) return;
            _accounts.SuspendLayout();
            try
            {
                for (int count = 0; count < MaxProgressUsersPerTick; count++)
                {
                    ScenarioRunEvent progress;
                    int key;
                    lock (_progressLock)
                    {
                        if (!_pendingKeys.TryDequeue(out key)) break;
                        if (!_pendingEvents.TryRemove(key, out progress)) continue;
                    }
                    DataGridViewRow row;
                    if (!_runRows.TryGetValue(key, out row)) continue;
                    row.Cells["State"].Value = progress.State;
                    SetStateColor(row, progress.State);
                    row.Cells["Step"].Value = progress.StepPath;
                    row.Cells["Sent"].Value = progress.MessagesSent;
                    row.Cells["Done"].Value = progress.StepsCompleted;
                    row.Cells["Loops"].Value = progress.LoopsCompleted;
                    row.Cells["Timeouts"].Value = progress.Timeouts;
                    row.Cells["Latency"].Value = progress.LatencyMs > 0 ? progress.LatencyMs.ToString("0") + " ms" : string.Empty;
                    row.Cells["Detail"].Value = progress.Detail;
                }
            }
            finally { _accounts.ResumeLayout(false); }
        }

        private void CompleteRun(ScenarioRunResult result, string error)
        {
            // Invalidate callbacks and drop queued nonterminal events before
            // installing final outcomes, so a later UI tick cannot undo them.
            ResetProgress();
            _running = false; _runCancellation = null; _userCancellations = null; _lastRunResult = result;
            if (result != null)
                foreach (ScenarioUserResult user in result.Users)
                {
                    DataGridViewRow row;
                    if (!_playerRows.TryGetValue(user.PlayerId, out row)) continue;
                    row.Cells["State"].Value = user.Outcome;
                    SetStateColor(row, user.Outcome);
                    row.Cells["Sent"].Value = user.MessagesSent;
                    row.Cells["Done"].Value = user.StepsCompleted;
                    row.Cells["Loops"].Value = user.LoopsCompleted;
                    row.Cells["Timeouts"].Value = user.Timeouts;
                    row.Cells["Detail"].Value = user.Error ?? user.Outcome + " after " + (user.ElapsedMs / 1000).ToString("0.0") + " s";
                }
            if (result == null)
                foreach (DataGridViewRow row in _runRows.Values)
                { row.Cells["State"].Value = "Failed"; row.Cells["Detail"].Value = error; SetStateColor(row, "Failed"); }
            _runSummary.Text = error == null && result != null ? result.ToString() : "Run failed: " + error;
            _runnerError.Text = error ?? string.Empty;
            _log("Scenarios: " + _runSummary.Text);
            UpdateRunControls();
        }

        private static void SetStateColor(DataGridViewRow row, string state)
        {
            row.Cells["State"].Style.ForeColor = state == "Failed" ? UiTheme.Danger : state == "Completed" ? UiTheme.Success : UiTheme.Ink;
        }

        private void StopSelectedUser()
        {
            if (!_running || _accounts.CurrentRow == null || _userCancellations == null) return;
            long id;
            CancellationTokenSource user;
            if (long.TryParse(Convert.ToString(_accounts.CurrentRow.Cells["PlayerId"].Value), out id) && _userCancellations.TryGetValue(id, out user))
            { Cancel(user); _accounts.CurrentRow.Cells["State"].Value = "Stopping"; }
        }

        private void StopAll()
        { Cancel(_runCancellation); if (_running) _runSummary.Text = "Stopping all users. Owned connections and waits are being canceled."; }

        private void UpdateRunControls()
        {
            if (_runSettings == null) return;
            _designer.Enabled = !_running;
            _runSettings.Enabled = !_running;
            _tlsButton.Enabled = !_running && _transport.SelectedIndex == 1;
            _importButton.Enabled = _addAccountButton.Enabled = _removeAccountButton.Enabled = _csvButton.Enabled = _showTokens.Enabled = !_running;
            _runButton.Enabled = !_running;
            _stopButton.Enabled = _stopUserButton.Enabled = _running;
            _accounts.ReadOnly = _running;
            _accounts.AllowUserToAddRows = _accounts.AllowUserToDeleteRows = !_running;
            _accounts.Columns["Token"].Visible = !_running;
        }

        public void Shutdown()
        {
            _shutdown = true;
            Cancel(_runCancellation);
        }

        private static void Cancel(CancellationTokenSource source)
        { if (source != null) try { source.Cancel(); } catch (ObjectDisposedException) { } }

        private void Post(Action action)
        {
            if (_shutdown || IsDisposed || Disposing || !IsHandleCreated) return;
            try { BeginInvoke((MethodInvoker)delegate { if (!_shutdown && !IsDisposed && !Disposing) action(); }); }
            catch (InvalidOperationException) { }
        }

        private void LoadFile()
        {
            using (OpenFileDialog dialog = new OpenFileDialog { Filter = "Scenario JSON (*.json)|*.json|All files (*.*)|*.*" })
                if (dialog.ShowDialog(this) == DialogResult.OK) TryDesigner(delegate { LoadProjectJson(File.ReadAllText(dialog.FileName)); });
        }

        private void SaveFile()
        {
            TryDesigner(delegate
            {
                string json = GetProjectJson(); ScenarioCodec.Validate(ScenarioCodec.Deserialize(json));
                using (SaveFileDialog dialog = new SaveFileDialog { Filter = "Scenario JSON (*.json)|*.json|All files (*.*)|*.*", DefaultExt = "json", AddExtension = true, FileName = "scenarios.json" })
                    if (dialog.ShowDialog(this) == DialogResult.OK) File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));
            });
        }

        private void ImportAccountsFile()
        {
            using (OpenFileDialog dialog = new OpenFileDialog { Filter = "Accounts CSV (*.csv)|*.csv|All files (*.*)|*.*" })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    try { ImportAccountsText(File.ReadAllText(dialog.FileName)); }
                    catch (Exception ex) { _runnerError.Text = ex.Message; }
        }

        private void ChooseCsv()
        {
            using (SaveFileDialog dialog = new SaveFileDialog { Filter = "Event CSV (*.csv)|*.csv|All files (*.*)|*.*", DefaultExt = "csv", AddExtension = true, FileName = "scenario-events.csv" })
                if (dialog.ShowDialog(this) == DialogResult.OK) { _csvPath = dialog.FileName; _csvLabel.Text = "CSV: " + Path.GetFileName(_csvPath); }
        }

        private void AskScenarioName(string title, string current, Action<string> apply)
        {
            using (Form dialog = new Form { Text = title, Font = Font, ClientSize = new Size(410, 120), FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false })
            {
                TableLayoutPanel layout = SurfaceLayout(1, 2); layout.Padding = new Padding(12); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                TextBox input = Input(current ?? "Scenario " + (_project.Scenarios.Count + 1)); layout.Controls.Add(input, 0, 0);
                FlowLayoutPanel actions = Flow(); actions.FlowDirection = FlowDirection.RightToLeft;
                Button ok = Button("OK", null, "primary"), cancel = Button("Cancel", null); ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
                actions.Controls.Add(ok); actions.Controls.Add(cancel); layout.Controls.Add(actions, 0, 1); dialog.Controls.Add(layout); dialog.AcceptButton = ok; dialog.CancelButton = cancel; UiTheme.Apply(dialog);
                if (dialog.ShowDialog(this) == DialogResult.OK) TryDesigner(delegate { apply(input.Text); });
            }
        }

        private void TryDesigner(Action action)
        {
            try { action(); }
            catch (Exception ex) { _designerError.Text = ex.Message; }
        }

        private void AddTool(TableLayoutPanel tools, string text, Action action, int index)
        { Button button = Button(text, delegate { TryDesigner(action); }); button.Dock = DockStyle.Fill; tools.Controls.Add(button, index % 3, index / 3); }

        private static int Number(TextBox input, string name, int min, int max)
        {
            int value;
            if (!int.TryParse(input.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < min || value > max)
                throw new FormatException(name + " must be a whole number from " + min + " to " + max + ".");
            return value;
        }

        private static ComboBox Choice() { return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0) }; }
        private static TextBox Input(string text = "") { return new TextBox { Text = text, Dock = DockStyle.Fill, Margin = new Padding(0) }; }
        private static Label ErrorLabel() { return new Label { AutoSize = true, Dock = DockStyle.Fill, Tag = "danger", Margin = new Padding(0, 2, 0, 4) }; }
        private static Button Button(string text, EventHandler click, string role = null)
        {
            Button button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(64, 30), Margin = new Padding(0, 1, 5, 3), Tag = role };
            if (click != null) button.Click += click;
            return button;
        }
        private static FlowLayoutPanel Flow() { return new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0) }; }
        private static TableLayoutPanel SurfaceLayout(int columns, int rows)
        {
            TableLayoutPanel panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows, Margin = new Padding(0) };
            for (int i = 0; i < columns; i++) panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            return panel;
        }
        private static TableLayoutPanel AutoGrid(int columns)
        {
            TableLayoutPanel panel = SurfaceLayout(columns, 0); panel.AutoSize = true; panel.AutoSizeMode = AutoSizeMode.GrowAndShrink; panel.Dock = DockStyle.Top;
            return panel;
        }
        private static Control Field(string caption, Control input)
        {
            TableLayoutPanel field = AutoGrid(1); field.Margin = new Padding(0, 1, 8, 5);
            field.Controls.Add(new Label { Text = caption, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 3) }, 0, 0);
            input.Margin = new Padding(0); field.Controls.Add(input, 0, 1); return field;
        }
        private static DataGridView Grid()
        {
            return new DataGridView { Dock = DockStyle.Fill, AutoGenerateColumns = false, RowHeadersVisible = false, AllowUserToResizeRows = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, BackgroundColor = Color.White, BorderStyle = BorderStyle.FixedSingle, EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None, RowTemplate = { Height = 27 } };
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { Shutdown(); _tips.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
