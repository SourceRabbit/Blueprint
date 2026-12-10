namespace Blueprint.Tests
{
    partial class Form1
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;
        private TableLayoutPanel fLayout;
        private Label fConnectionStringLabel;
        private TextBox fConnectionStringTextBox;
        private GroupBox fTestsGroupBox;
        private CheckedListBox fTestsListBox;
        private Label fNoTestsLabel;
        private Button fRunTestsButton;
        private GroupBox fResultsGroupBox;
        private ListBox fResultsListBox;

        /// <summary>
        /// Releases the form's resources.
        /// </summary>
        /// <param name="disposing">Whether to release managed resources.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && components != null)
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Initializes the form's designer-managed state.
        /// </summary>
        private void InitializeComponent()
        {
            fLayout = new TableLayoutPanel();
            fConnectionStringLabel = new Label();
            fConnectionStringTextBox = new TextBox();
            fTestsGroupBox = new GroupBox();
            fTestsListBox = new CheckedListBox();
            fNoTestsLabel = new Label();
            fRunTestsButton = new Button();
            fResultsGroupBox = new GroupBox();
            fResultsListBox = new ListBox();
            fLayout.SuspendLayout();
            fTestsGroupBox.SuspendLayout();
            fResultsGroupBox.SuspendLayout();
            SuspendLayout();
            // 
            // fLayout
            // 
            fLayout.ColumnCount = 1;
            fLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            fLayout.Controls.Add(fConnectionStringLabel, 0, 0);
            fLayout.Controls.Add(fConnectionStringTextBox, 0, 1);
            fLayout.Controls.Add(fTestsGroupBox, 0, 2);
            fLayout.Controls.Add(fRunTestsButton, 0, 3);
            fLayout.Controls.Add(fResultsGroupBox, 0, 4);
            fLayout.Dock = DockStyle.Fill;
            fLayout.Location = new Point(0, 0);
            fLayout.Name = "fLayout";
            fLayout.Padding = new Padding(12);
            fLayout.RowCount = 5;
            fLayout.RowStyles.Add(new RowStyle());
            fLayout.RowStyles.Add(new RowStyle());
            fLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 65F));
            fLayout.RowStyles.Add(new RowStyle());
            fLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 35F));
            fLayout.Size = new Size(800, 450);
            fLayout.TabIndex = 0;
            // 
            // fConnectionStringLabel
            // 
            fConnectionStringLabel.AutoSize = true;
            fConnectionStringLabel.Location = new Point(15, 12);
            fConnectionStringLabel.Name = "fConnectionStringLabel";
            fConnectionStringLabel.Size = new Size(102, 15);
            fConnectionStringLabel.TabIndex = 0;
            fConnectionStringLabel.Text = "Connection string";
            // 
            // fConnectionStringTextBox
            // 
            fConnectionStringTextBox.AccessibleName = "Connection string";
            fConnectionStringTextBox.Dock = DockStyle.Fill;
            fConnectionStringTextBox.Location = new Point(15, 30);
            fConnectionStringTextBox.Margin = new Padding(3, 3, 3, 9);
            fConnectionStringTextBox.Name = "fConnectionStringTextBox";
            fConnectionStringTextBox.Size = new Size(770, 23);
            fConnectionStringTextBox.TabIndex = 1;
            fConnectionStringTextBox.Text = "Server=.;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;";
            // 
            // fTestsGroupBox
            // 
            fTestsGroupBox.Controls.Add(fTestsListBox);
            fTestsGroupBox.Controls.Add(fNoTestsLabel);
            fTestsGroupBox.Dock = DockStyle.Fill;
            fTestsGroupBox.Location = new Point(15, 65);
            fTestsGroupBox.Name = "fTestsGroupBox";
            fTestsGroupBox.Padding = new Padding(8);
            fTestsGroupBox.Size = new Size(770, 215);
            fTestsGroupBox.TabIndex = 2;
            fTestsGroupBox.TabStop = false;
            fTestsGroupBox.Text = "Tests";
            // 
            // fTestsListBox
            // 
            fTestsListBox.AccessibleName = "Available tests";
            fTestsListBox.CheckOnClick = true;
            fTestsListBox.Dock = DockStyle.Fill;
            fTestsListBox.HorizontalScrollbar = true;
            fTestsListBox.IntegralHeight = false;
            fTestsListBox.Location = new Point(8, 24);
            fTestsListBox.Name = "fTestsListBox";
            fTestsListBox.Size = new Size(754, 183);
            fTestsListBox.TabIndex = 0;
            // 
            // fNoTestsLabel
            // 
            fNoTestsLabel.Dock = DockStyle.Fill;
            fNoTestsLabel.Location = new Point(8, 24);
            fNoTestsLabel.Name = "fNoTestsLabel";
            fNoTestsLabel.Size = new Size(754, 183);
            fNoTestsLabel.TabIndex = 1;
            fNoTestsLabel.Text = "No tests are registered.";
            // 
            // fRunTestsButton
            // 
            fRunTestsButton.Anchor = AnchorStyles.Right;
            fRunTestsButton.AutoSize = true;
            fRunTestsButton.Location = new Point(685, 286);
            fRunTestsButton.MinimumSize = new Size(100, 30);
            fRunTestsButton.Name = "fRunTestsButton";
            fRunTestsButton.Size = new Size(100, 30);
            fRunTestsButton.TabIndex = 3;
            fRunTestsButton.Text = "Run Tests";
            fRunTestsButton.Click += RunTestsButtonClick;
            // 
            // fResultsGroupBox
            // 
            fResultsGroupBox.Controls.Add(fResultsListBox);
            fResultsGroupBox.Dock = DockStyle.Fill;
            fResultsGroupBox.Location = new Point(15, 322);
            fResultsGroupBox.Name = "fResultsGroupBox";
            fResultsGroupBox.Padding = new Padding(8);
            fResultsGroupBox.Size = new Size(770, 113);
            fResultsGroupBox.TabIndex = 4;
            fResultsGroupBox.TabStop = false;
            fResultsGroupBox.Text = "Results";
            // 
            // fResultsListBox
            // 
            fResultsListBox.AccessibleName = "Test results";
            fResultsListBox.Dock = DockStyle.Fill;
            fResultsListBox.HorizontalScrollbar = true;
            fResultsListBox.IntegralHeight = false;
            fResultsListBox.Location = new Point(8, 24);
            fResultsListBox.Name = "fResultsListBox";
            fResultsListBox.Size = new Size(754, 81);
            fResultsListBox.TabIndex = 0;
            // 
            // Form1
            // 
            AutoScaleDimensions = new SizeF(7F, 15F);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(800, 450);
            Controls.Add(fLayout);
            MinimumSize = new Size(480, 340);
            Name = "Form1";
            Text = "Blueprint Tests";
            fLayout.ResumeLayout(false);
            fLayout.PerformLayout();
            fTestsGroupBox.ResumeLayout(false);
            fResultsGroupBox.ResumeLayout(false);
            ResumeLayout(false);
        }

        #endregion
    }
}
