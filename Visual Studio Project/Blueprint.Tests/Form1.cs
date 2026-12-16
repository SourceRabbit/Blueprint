using Blueprint.Tests.DefaultForeignKey;
using Blueprint.Tests.DeleteEntitiesPerformance;
using Blueprint.Tests.InsertEntitiesPerformance;
using Blueprint.Tests.Sessions;
using Blueprint.Tests.SessionsPerformance;
using Blueprint.Tests.UpdateEntitiesPerformance;

namespace Blueprint.Tests
{
    public partial class Form1 : Form
    {
        private static readonly (string Title, string Description, Func<string, BlueprintTest> Create)[] fTests =
        [
            ("Product Insert Test", "Inserts 100,000 products one at a time, and drops the database.",
                delegate(string connectionString)
                {
                    return new BlueprintTest_InsertEntitiesPerformance(connectionString);
                }),
            ("Product Update Test", "Inserts 50,000 products one at a time, then updates their prices and descriptions.",
                delegate(string connectionString)
                {
                    return new BlueprintTest_UpdateEntitiesPerformance(connectionString);
                }),
            ("Product Delete Test", "Inserts 50,000 products one at a time, then deletes them one at a time.",
                delegate(string connectionString)
                {
                    return new BlueprintTest_DeleteEntitiesPerformance(connectionString);
                }),
            ("Default Foreign Key Test", "Checks backfill, manual selection and replacement after assignment changes.",
                delegate(string connectionString)
                {
                    return new BlueprintTest_DefaultForeignKey(connectionString);
                }),
            ("Session Manager Test", "1,000 users, 20 pages each, 4 round-robin front ends.",
                delegate(string connectionString)
                {
                    return new BlueprintTest_SessionManager(connectionString);
                }),
            ("Sessions Performance Test", "1,000,000 active sessions, 10,000 new users, 20 pages each, 4 round-robin front ends.",
                delegate(string connectionString)
                {
                    return new BlueprintTest_SessionsPerformance(connectionString);
                })
        ];
        private bool fTestsRunning;

        /// <summary>
        /// Initializes the test runner and displays the registered tests.
        /// </summary>
        public Form1()
        {
            InitializeComponent();

            foreach ((string title, string description, Func<string, BlueprintTest> _) in fTests)
            {
                fTestsListBox.Items.Add($"{title} - {description}");
            }

            fTestsListBox.Visible = fTests.Length > 0;
            fNoTestsLabel.Visible = fTests.Length == 0;
            fRunTestsButton.Enabled = fTests.Length > 0;
        }

        /// <summary>
        /// Lets active tests finish before closing the runner in response to a user action.
        /// </summary>
        /// <param name="e">The event data for the close request.</param>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);

            if (e.CloseReason == CloseReason.UserClosing && fTestsRunning)
            {
                e.Cancel = true;
            }
        }

        /// <summary>
        /// Runs the selected tests in list order and reports each result.
        /// </summary>
        /// <param name="sender">The button that started the run.</param>
        /// <param name="e">The event data for the click.</param>
        private async void RunTestsButtonClick(object? sender, EventArgs e)
        {
            fResultsListBox.Items.Clear();
            int[] selectedTests = fTestsListBox.CheckedIndices.Cast<int>().ToArray();
            if (selectedTests.Length == 0)
            {
                fResultsListBox.Items.Add("Select at least one test.");
                fTestsListBox.Focus();
                return;
            }

            string connectionString = fConnectionStringTextBox.Text;
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                fResultsListBox.Items.Add("Enter a connection string.");
                fConnectionStringTextBox.Focus();
                return;
            }

            fTestsRunning = true;
            fConnectionStringTextBox.ReadOnly = true;
            fTestsListBox.Enabled = false;
            fRunTestsButton.Enabled = false;
            fRunTestsButton.Text = "Running...";

            try
            {
                foreach (int testIndex in selectedTests)
                {
                    (string title, string _, Func<string, BlueprintTest> create) = fTests[testIndex];
                    int resultIndex = fResultsListBox.Items.Add($"{title} - Running...");
                    fResultsListBox.TopIndex = resultIndex;

                    try
                    {
                        long elapsedMilliseconds = await Task.Run(delegate
                        {
                            BlueprintTest test = create(connectionString);
                            return test.Run();
                        });
                        fResultsListBox.Items[resultIndex] = $"{title} - {elapsedMilliseconds} ms";
                    }
                    catch (Exception exception)
                    {
                        fResultsListBox.Items[resultIndex] = $"{title} - Failed: {exception.Message}";
                    }
                }
            }
            finally
            {
                fConnectionStringTextBox.ReadOnly = false;
                fTestsListBox.Enabled = true;
                fRunTestsButton.Text = "Run Tests";
                fRunTestsButton.Enabled = true;
                fTestsRunning = false;
            }
        }
    }
}
