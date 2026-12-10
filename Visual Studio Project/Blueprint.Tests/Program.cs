namespace Blueprint.Tests
{
    internal static class Program
    {
        /// <summary>
        /// Starts the Windows Forms application.
        /// </summary>
        [STAThread]
        private static void Main()
        {
            ApplicationConfiguration.Initialize();
            using (Form1 form = new Form1())
            {
                Application.Run(form);
            }
        }
    }
}
