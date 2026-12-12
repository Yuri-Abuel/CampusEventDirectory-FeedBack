using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace CampusEventDirectoryFeedBack
{
    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                Database.InitializeSql();
                Database.InitializeMongoAndSyncEvents();
                Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                MessageBox.Show("The application could not start. Check the SQL Server and MongoDB connection settings.\n\n" + ex.Message,
                    "Campus Event Portal - Startup Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    internal static class AppConfig
    {
        public const string SqlConnectionString = @"Data Source=(localdb)\MSSQLLocalDB;Initial Catalog=CampusEventPortalDB;Integrated Security=True;TrustServerCertificate=True;";

        public static readonly string MongoConnectionString =
            Environment.GetEnvironmentVariable("CAMPUS_MONGODB_URI") ?? "";
        public const string MongoDatabaseName = "CampusEventDB";
    }

    public class EventFeedback
    {
        [BsonId] public ObjectId Id { get; set; }
        public int EventSqlId { get; set; }
        public int Rating { get; set; }
        public bool IsAnonymous { get; set; }
        public string ReviewerName { get; set; }
        public string Comment { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    // MongoDB copy of each event, linked to dbo.Events by EventSqlId.
    public class CampusEventDocument
    {
        [BsonId]
        public int EventSqlId { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string Category { get; set; }
        public string Status { get; set; }
        public DateTime EventDate { get; set; }
        public string TimeText { get; set; }
        public string Venue { get; set; }
        public string Organizer { get; set; }
        public DateTime LastSyncedAt { get; set; }
    }

    internal class EventRow
    {
        public int Id;
        public string Title, Description, Category, Status, DateText, TimeText, Venue, Organizer;
        public double AverageRating;
        public int FeedbackCount;
    }

    internal static class Database
    {
        private static MongoClient MongoClientInstance
        {
            get
            {
                if (String.IsNullOrWhiteSpace(AppConfig.MongoConnectionString))
                    throw new InvalidOperationException("MongoDB is not configured. Set the CAMPUS_MONGODB_URI environment variable.");
                return new MongoClient(AppConfig.MongoConnectionString);
            }
        }

        private static IMongoCollection<EventFeedback> Feedbacks =>
            MongoClientInstance.GetDatabase(AppConfig.MongoDatabaseName).GetCollection<EventFeedback>("Feedbacks");

        private static IMongoCollection<CampusEventDocument> MongoEvents =>
            MongoClientInstance.GetDatabase(AppConfig.MongoDatabaseName).GetCollection<CampusEventDocument>("Events");


        public static void InitializeMongoAndSyncEvents()
        {
            // Test MongoDB connection.
            MongoClientInstance.GetDatabase(AppConfig.MongoDatabaseName)
                .RunCommand<BsonDocument>(new BsonDocument("ping", 1));

            // Import existing SQL Server events into MongoDB.
            foreach (var ev in GetEvents("", "All statuses"))
            {
                UpsertMongoEvent(ev);
            }
        }


        private static void UpsertMongoEvent(EventRow e)
        {
            var document = new CampusEventDocument
            {
                EventSqlId = e.Id,
                Title = e.Title,
                Description = e.Description,
                Category = e.Category,
                Status = e.Status,
                EventDate = DateTime.Parse(e.DateText),
                TimeText = e.TimeText,
                Venue = e.Venue,
                Organizer = e.Organizer,
                LastSyncedAt = DateTime.UtcNow
            };

            MongoEvents.ReplaceOne(
                x => x.EventSqlId == e.Id,
                document,
                new ReplaceOptions { IsUpsert = true });
        }

        public static void InitializeSql()
        {
            string masterConnection = AppConfig.SqlConnectionString.Replace("Initial Catalog=CampusEventPortalDB;", "Initial Catalog=master;");
            using (var master = new SqlConnection(masterConnection))
            {
                master.Open();
                using (var createDb = new SqlCommand("IF DB_ID(N'CampusEventPortalDB') IS NULL CREATE DATABASE CampusEventPortalDB;", master))
                    createDb.ExecuteNonQuery();
            }

            using (var c = new SqlConnection(AppConfig.SqlConnectionString))
            {
                c.Open();
                string sql = @"
IF OBJECT_ID('dbo.Events','U') IS NULL
BEGIN
 CREATE TABLE dbo.Events(
  Id INT IDENTITY(1,1) PRIMARY KEY,
  Title NVARCHAR(180) NOT NULL,
  Description NVARCHAR(MAX) NULL,
  Category NVARCHAR(80) NOT NULL,
  Status NVARCHAR(30) NOT NULL,
  EventDate DATE NOT NULL,
  TimeText NVARCHAR(80) NULL,
  Venue NVARCHAR(180) NOT NULL,
  Organizer NVARCHAR(180) NOT NULL,
  CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
 );
END;
IF NOT EXISTS (SELECT 1 FROM dbo.Events)
BEGIN
 INSERT INTO dbo.Events(Title,Description,Category,Status,EventDate,TimeText,Venue,Organizer) VALUES
 ('Undergraduate Research Expo','Meet student researchers and explore projects from labs and classrooms across campus.','Academic','Upcoming','2026-10-15','10:00 AM - 2:00 PM','Innovation Hall, Atrium','Office of Undergraduate Research'),
 ('Student Organizations Fair','Find a club, meet student leaders, and learn how to get involved on campus this semester.','Org Fair','Upcoming','2026-10-22','12:00 PM - 4:00 PM','Student Union, Main Quad','Office of Student Engagement'),
 ('Fall Internship & Career Fair','Meet employers, explore internships, and get advice on your next career step.','Career','Upcoming','2026-11-03','11:00 AM - 3:00 PM','University Center, Grand Ballroom','Career Development Center'),
 ('Design Thinking Lab','Work in small teams to frame a problem, sketch ideas, and test a quick prototype.','Workshop','Completed','2026-10-08','2:00 PM - 4:00 PM','Design Studio, Room 204','School of Design'),
 ('Faculty Lecture: AI & Ethics','Examine how AI shapes everyday decisions in a faculty lecture and audience Q&A.','Academic','Completed','2026-09-30','4:00 PM - 5:30 PM','West Hall, Lecture Theatre','Department of Philosophy'),
 ('Campus Arts Showcase','See student artwork and hear live music at an evening celebrating campus creativity.','Arts & Culture','Completed','2026-09-18','6:00 PM - 8:30 PM','Performing Arts Center, Gallery','School of Arts & Humanities');
END;";
                using (var cmd = new SqlCommand(sql, c)) cmd.ExecuteNonQuery();
            }
        }

        public static List<EventRow> GetEvents(string search, string status)
        {
            var rows = new List<EventRow>();
            using (var c = new SqlConnection(AppConfig.SqlConnectionString))
            using (var cmd = new SqlCommand(@"SELECT Id,Title,Description,Category,Status,CONVERT(varchar(11),EventDate,106) AS EventDate,TimeText,Venue,Organizer FROM dbo.Events WHERE (@s='' OR Title LIKE @like OR Venue LIKE @like OR Organizer LIKE @like OR Category LIKE @like) AND (@st='All statuses' OR Status=@st) ORDER BY EventDate DESC", c))
            {
                cmd.Parameters.AddWithValue("@s", search ?? "");
                cmd.Parameters.AddWithValue("@like", "%" + (search ?? "") + "%");
                cmd.Parameters.AddWithValue("@st", String.IsNullOrWhiteSpace(status) ? "All statuses" : status);
                c.Open();
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        rows.Add(new EventRow
                        {
                            Id = (int)r["Id"],
                            Title = Convert.ToString(r["Title"]),
                            Description = Convert.ToString(r["Description"]),
                            Category = Convert.ToString(r["Category"]),
                            Status = Convert.ToString(r["Status"]),
                            DateText = Convert.ToString(r["EventDate"]),
                            TimeText = Convert.ToString(r["TimeText"]),
                            Venue = Convert.ToString(r["Venue"]),
                            Organizer = Convert.ToString(r["Organizer"])
                        });
                    }
                }
            }
            foreach (var e in rows)
            {
                var feedback = GetFeedback(e.Id);
                e.FeedbackCount = feedback.Count;
                e.AverageRating = feedback.Count == 0 ? 0 : Math.Round(feedback.Average(x => x.Rating), 1);
            }
            return rows;
        }

        public static void SaveEvent(EventRow e)
        {
            using (var c = new SqlConnection(AppConfig.SqlConnectionString))
            using (var cmd = new SqlCommand(e.Id == 0
                ? @"INSERT INTO dbo.Events(Title,Description,Category,Status,EventDate,TimeText,Venue,Organizer)
                    VALUES(@t,@d,@cat,@st,@date,@time,@v,@o); SELECT CAST(SCOPE_IDENTITY() AS INT);"
                : @"UPDATE dbo.Events SET Title=@t,Description=@d,Category=@cat,Status=@st,EventDate=@date,TimeText=@time,Venue=@v,Organizer=@o WHERE Id=@id", c))
            {
                cmd.Parameters.AddWithValue("@t", e.Title);
                cmd.Parameters.AddWithValue("@d", e.Description ?? "");
                cmd.Parameters.AddWithValue("@cat", e.Category);
                cmd.Parameters.AddWithValue("@st", e.Status);
                cmd.Parameters.AddWithValue("@date", DateTime.Parse(e.DateText));
                cmd.Parameters.AddWithValue("@time", e.TimeText ?? "");
                cmd.Parameters.AddWithValue("@v", e.Venue);
                cmd.Parameters.AddWithValue("@o", e.Organizer);
                if (e.Id != 0) cmd.Parameters.AddWithValue("@id", e.Id);

                c.Open();
                if (e.Id == 0)
                    e.Id = (int)cmd.ExecuteScalar();
                else
                    cmd.ExecuteNonQuery();
            }

            // Mirror the saved SQL event into MongoDB's Events collection.
            UpsertMongoEvent(e);
        }

        public static void DeleteEvent(int id)
        {
            using (var c = new SqlConnection(AppConfig.SqlConnectionString))
            using (var cmd = new SqlCommand("DELETE FROM dbo.Events WHERE Id=@id", c))
            {
                cmd.Parameters.AddWithValue("@id", id);
                c.Open();
                cmd.ExecuteNonQuery();
            }

            MongoEvents.DeleteOne(x => x.EventSqlId == id);
        }

        public static List<EventFeedback> GetFeedback(int id)
        {
            return Feedbacks.Find(x => x.EventSqlId == id).SortByDescending(x => x.CreatedAt).ToList();
        }
        public static void AddFeedback(EventFeedback f) { f.CreatedAt = DateTime.UtcNow; Feedbacks.InsertOne(f); }
        public static int CountEvents() { using (var c = new SqlConnection(AppConfig.SqlConnectionString)) using (var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.Events", c)) { c.Open(); return (int)cmd.ExecuteScalar(); } }
        public static int CountUpcoming() { using (var c = new SqlConnection(AppConfig.SqlConnectionString)) using (var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.Events WHERE Status='Upcoming'", c)) { c.Open(); return (int)cmd.ExecuteScalar(); } }
        public static List<EventFeedback> AllFeedback() { return Feedbacks.Find(FilterDefinition<EventFeedback>.Empty).ToList(); }
    }

    public class MainForm : Form
    {
        private readonly Color navy = Color.FromArgb(17, 24, 39);
        private readonly Color blue = Color.FromArgb(37, 99, 235);
        private readonly Color bg = Color.FromArgb(244, 247, 251);
        private readonly Color ink = Color.FromArgb(30, 41, 59);
        private readonly Color muted = Color.FromArgb(100, 116, 139);
        private readonly Color line = Color.FromArgb(226, 232, 240);
        private Panel content;
        private FlowLayoutPanel cards;
        private DataGridView grid;
        private TextBox searchBox;
        private ComboBox statusBox;
        private string currentPage = "directory";

        public MainForm()
        {
            Text = "Campus Event Directory & Feedback";
            StartPosition = FormStartPosition.CenterScreen;
            WindowState = FormWindowState.Maximized;
            MinimumSize = new Size(1180, 740);
            BackColor = bg;
            Font = new Font("Segoe UI", 9F);
            BuildShell();
            ShowDirectory();
        }

        private void BuildShell()
        {
            // para to sa TableLayoutPanel para hindi ma apektuhan yung sidebar and main content from covering one another.
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = bg, Margin = Padding.Empty };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 264));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            var side = new Panel { Dock = DockStyle.Fill, BackColor = navy, Padding = new Padding(22, 26, 20, 20) };
            root.Controls.Add(side, 0, 0);

            var sideLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, BackColor = navy, Margin = Padding.Empty };
            sideLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            sideLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
            sideLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            sideLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            sideLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            sideLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            sideLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            sideLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            side.Controls.Add(sideLayout);

            var brand = new Label { Text = "▣  CAMPUS EVENT\n     DIRECTORY", Dock = DockStyle.Fill, ForeColor = Color.White, Font = new Font("Segoe UI", 17F, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
            sideLayout.Controls.Add(brand, 0, 0);
            var section = new Label { Text = "CAMPUS LIFE", Dock = DockStyle.Fill, ForeColor = Color.FromArgb(148, 163, 184), Font = new Font("Segoe UI", 8F, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
            sideLayout.Controls.Add(section, 0, 1);
            sideLayout.Controls.Add(NavButton("▦   Events Directory", ShowDirectory), 0, 2);
            sideLayout.Controls.Add(NavButton("▤   Organizer Dashboard", ShowDashboard), 0, 3);
            sideLayout.Controls.Add(NavButton("＋   Create New Event", () => OpenEventEditor(null)), 0, 4);
            var spacer = new Panel { Dock = DockStyle.Fill, BackColor = navy };
            sideLayout.Controls.Add(spacer, 0, 5);
            var foot = new Label { Text = "CAMPUS EVENT PORTAL  •  DESKTOP", Dock = DockStyle.Fill, ForeColor = Color.FromArgb(148, 163, 184), Font = new Font("Segoe UI", 7.5F), TextAlign = ContentAlignment.MiddleLeft };
            sideLayout.Controls.Add(foot, 0, 6);

            var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = bg, Margin = Padding.Empty };
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            main.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(main, 1, 0);

            var top = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(28, 0, 28, 0) };
            var topText = new Label { Text = "CAMPUS EVENT MANAGEMENT", Dock = DockStyle.Left, AutoSize = false, Width = 330, ForeColor = muted, Font = new Font("Segoe UI", 9F, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
            var topRight = new Label { Text = "Organizer Workspace   |   2026", Dock = DockStyle.Right, AutoSize = false, Width = 250, ForeColor = muted, Font = new Font("Segoe UI", 9F), TextAlign = ContentAlignment.MiddleRight };
            top.Controls.Add(topRight); top.Controls.Add(topText);
            main.Controls.Add(top, 0, 0);

            content = new Panel { Dock = DockStyle.Fill, BackColor = bg, Padding = new Padding(34, 30, 34, 30), AutoScroll = true };
            main.Controls.Add(content, 0, 1);
        }

        private Button NavButton(string text, Action action)
        {
            var b = new Button { Text = text, Dock = DockStyle.Fill, Height = 44, FlatStyle = FlatStyle.Flat, BackColor = navy, ForeColor = Color.White, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 9.5F, FontStyle.Bold), Padding = new Padding(12, 0, 0, 0), Cursor = Cursors.Hand, Margin = new Padding(0, 2, 0, 2) };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(30, 41, 59);
            b.Click += (s, e) => action();
            return b;
        }

        private Button ActionButton(string text, bool primary, Action action)
        {
            var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(120, 38), FlatStyle = FlatStyle.Flat, BackColor = primary ? blue : Color.White, ForeColor = primary ? Color.White : ink, Font = new Font("Segoe UI", 9.5F, FontStyle.Bold), Padding = new Padding(16, 8, 16, 8), Cursor = Cursors.Hand, Margin = new Padding(0, 0, 10, 0) };
            b.FlatAppearance.BorderSize = primary ? 0 : 1;
            b.FlatAppearance.BorderColor = line;
            b.Click += (s, e) => action();
            return b;
        }

        private Label TextLabel(string text, int size, bool bold, Color color)
        {
            return new Label { Text = text, AutoSize = true, Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular), ForeColor = color, Margin = new Padding(0, 3, 0, 3) };
        }

        private TableLayoutPanel NewPageLayout(int rows)
        {
            var page = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = rows, BackColor = bg, Margin = Padding.Empty, Padding = Padding.Empty };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            content.Controls.Clear();
            content.Controls.Add(page);
            return page;
        }

        private Panel PageHeader(string title, string subtitle)
        {
            var panel = new Panel { Dock = DockStyle.Fill, Height = 84, BackColor = bg, Margin = Padding.Empty };
            var titleLabel = new Label { Text = title, Location = new Point(0, 0), AutoSize = true, MaximumSize = new Size(Math.Max(300, content.ClientSize.Width - 80), 40), Font = new Font("Arial", 24F, FontStyle.Bold), ForeColor = ink };
            var subLabel = new Label { Text = subtitle, Location = new Point(2, 43), AutoSize = true, MaximumSize = new Size(Math.Max(300, content.ClientSize.Width - 80), 40), Font = new Font("Segoe UI", 10F), ForeColor = muted };
            panel.Controls.Add(titleLabel); panel.Controls.Add(subLabel);
            return panel;
        }

        private void ShowDirectory()
        {
            currentPage = "directory";
            var page = NewPageLayout(3);
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.Controls.Add(PageHeader("Event Directory", "Discover campus activities, workshops, and student experiences."), 0, 0);

            var filters = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(0, 5, 0, 8), BackColor = bg, Margin = Padding.Empty };
            searchBox = new TextBox { Width = 320, Height = 32, Font = new Font("Segoe UI", 10F), Margin = new Padding(0, 3, 12, 0) };
            searchBox.TextChanged += (s, e) => LoadDirectoryCards();
            statusBox = new ComboBox { Width = 170, Height = 32, DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9.5F), Margin = new Padding(0, 3, 12, 0) };
            statusBox.Items.AddRange(new object[] { "All statuses", "Upcoming", "Ongoing", "Completed" });
            statusBox.SelectedIndex = 0;
            statusBox.SelectedIndexChanged += (s, e) => LoadDirectoryCards();
            filters.Controls.Add(searchBox); filters.Controls.Add(statusBox);
            page.Controls.Add(filters, 0, 1);

            cards = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, AutoScroll = false, WrapContents = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 10, 0, 10), BackColor = bg, Margin = Padding.Empty };
            page.Controls.Add(cards, 0, 2);
            content.Resize += Content_Resize;
            LoadDirectoryCards();
        }

        private void Content_Resize(object sender, EventArgs e)
        {
            if (currentPage == "directory" && cards != null && !cards.IsDisposed)
                LoadDirectoryCards();
        }

        private void LoadDirectoryCards()
        {
            if (cards == null || currentPage != "directory" || searchBox == null || statusBox == null) return;
            cards.SuspendLayout();
            cards.Controls.Clear();
            var list = Database.GetEvents(searchBox.Text, Convert.ToString(statusBox.SelectedItem));
            int available = Math.Max(720, content.ClientSize.Width - 80);
            int columns = available >= 1120 ? 3 : (available >= 700 ? 2 : 1);
            int cardWidth = Math.Max(300, Math.Min(420, (available - (columns - 1) * 20) / columns));
            foreach (var ev in list)
            {
                var card = new Panel { Width = cardWidth, Height = 292, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 0, 20, 20), Padding = new Padding(18) };
                var title = new Label { Text = ev.Title, Location = new Point(16, 14), Size = new Size(cardWidth - 38, 48), Font = new Font("Segoe UI", 14F, FontStyle.Bold), ForeColor = ink };
                var category = new Label { Text = ev.Category + "   •   " + ev.Status, Location = new Point(18, 66), AutoSize = true, Font = new Font("Segoe UI", 8.5F, FontStyle.Bold), ForeColor = blue };
                var description = new Label { Text = ev.Description, Location = new Point(18, 94), Size = new Size(cardWidth - 38, 58), Font = new Font("Segoe UI", 9F), ForeColor = muted };
                var details = new Label { Text = "Date: " + ev.DateText + "   |   " + ev.TimeText + "\nVenue: " + ev.Venue + "\nRating: " + ev.AverageRating.ToString("0.0") + " ★   •   " + ev.FeedbackCount + " feedback", Location = new Point(18, 164), Size = new Size(cardWidth - 38, 64), Font = new Font("Segoe UI", 9F), ForeColor = muted };
                var view = ActionButton("View Details & Feedback", true, () => ShowDetails(ev.Id));
                view.Location = new Point(18, 238); view.Size = new Size(230, 38);
                card.Controls.Add(title); card.Controls.Add(category); card.Controls.Add(description); card.Controls.Add(details); card.Controls.Add(view);
                cards.Controls.Add(card);
            }
            if (list.Count == 0) cards.Controls.Add(TextLabel("No events found. Create an event or change your search.", 10, false, muted));
            cards.ResumeLayout();
        }

        private void ShowDashboard()
        {
            currentPage = "dashboard";
            var page = NewPageLayout(5);
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 300));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            page.Controls.Add(PageHeader("Organizer Dashboard", "Manage campus events and monitor feedback submitted by students."), 0, 0);

            var feedback = Database.AllFeedback();
            var kpis = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 8, 0, 8), Margin = Padding.Empty };
            AddKpi(kpis, "Total Campus Events", Database.CountEvents().ToString());
            AddKpi(kpis, "Upcoming Events", Database.CountUpcoming().ToString());
            AddKpi(kpis, "Total Feedback", feedback.Count.ToString());
            AddKpi(kpis, "Overall Rating", (feedback.Count == 0 ? 0 : feedback.Average(x => x.Rating)).ToString("0.0") + " ★");
            page.Controls.Add(kpis, 0, 1);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 4), Margin = Padding.Empty };
            actions.Controls.Add(ActionButton("+ Add New Event", true, () => OpenEventEditor(null)));
            actions.Controls.Add(ActionButton("Refresh", false, ShowDashboard));
            page.Controls.Add(actions, 0, 2);

            grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.White, BorderStyle = BorderStyle.FixedSingle, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, EnableHeadersVisualStyles = false, Font = new Font("Segoe UI", 9F) };
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(239, 246, 255);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = ink;
            grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            grid.ColumnHeadersHeight = 48; grid.RowTemplate.Height = 44;
            grid.GridColor = line;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(219, 234, 254);
            grid.DefaultCellStyle.SelectionForeColor = ink;
            grid.DefaultCellStyle.Padding = new Padding(8, 4, 8, 4);
            grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(8, 4, 8, 4);
            grid.Columns.Add("Id", "ID"); grid.Columns.Add("Title", "Event Name & Category"); grid.Columns.Add("Date", "Date & Venue"); grid.Columns.Add("Status", "Status"); grid.Columns.Add("Rating", "Average Rating"); grid.Columns.Add("Feedback", "Feedback Count");
            foreach (var ev in Database.GetEvents("", "All statuses"))
                grid.Rows.Add(ev.Id, ev.Title + "  •  " + ev.Category, ev.DateText + "  •  " + ev.Venue, ev.Status, ev.FeedbackCount == 0 ? "—" : ev.AverageRating.ToString("0.0") + " ★", ev.FeedbackCount);
            page.Controls.Add(grid, 0, 3);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 0), Margin = Padding.Empty };
            bottom.Controls.Add(ActionButton("Edit Selected", false, EditSelected));
            bottom.Controls.Add(ActionButton("Delete Selected", false, DeleteSelected));
            bottom.Controls.Add(ActionButton("View Feedback", false, ViewSelectedFeedback));
            page.Controls.Add(bottom, 0, 4);
        }

        private void AddKpi(FlowLayoutPanel parent, string title, string value)
        {
            var card = new Panel { Width = 232, Height = 96, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 0, 12, 0), Padding = new Padding(13) };
            card.Controls.Add(new Label { Text = title, Location = new Point(15, 12), AutoSize = true, Font = new Font("Segoe UI", 8.5F), ForeColor = muted });
            card.Controls.Add(new Label { Text = value, Location = new Point(15, 39), AutoSize = true, Font = new Font("Segoe UI", 22F, FontStyle.Bold), ForeColor = blue });
            parent.Controls.Add(card);
        }

        private int SelectedId()
        {
            if (grid == null || grid.SelectedRows.Count == 0) return 0;
            return Convert.ToInt32(grid.SelectedRows[0].Cells[0].Value);
        }
        private void EditSelected()
        {
            int id = SelectedId();
            if (id == 0) { MessageBox.Show("Please select an event first."); return; }
            var ev = Database.GetEvents("", "All statuses").First(x => x.Id == id);
            OpenEventEditor(ev);
        }
        private void DeleteSelected()
        {
            int id = SelectedId();
            if (id == 0) { MessageBox.Show("Please select an event first."); return; }
            if (MessageBox.Show("Delete this event? Feedback documents in MongoDB will remain for record keeping.", "Confirm Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            {
                Database.DeleteEvent(id); ShowDashboard();
            }
        }
        private void ViewSelectedFeedback()
        {
            int id = SelectedId();
            if (id == 0) { MessageBox.Show("Please select an event first."); return; }
            ShowDetails(id);
        }

        private void OpenEventEditor(EventRow existing)
        {
            using (var form = new Form { Text = existing == null ? "Create New Event" : "Edit Event", Size = new Size(540, 680), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, BackColor = bg })
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22), ColumnCount = 1, AutoScroll = true };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                form.Controls.Add(layout);
                TextBox title = AddTextField(layout, "Event Title");
                TextBox description = AddTextField(layout, "Description", true);
                ComboBox category = AddComboField(layout, "Category", new[] { "Academic", "Org Fair", "Career", "Workshop", "Arts & Culture", "Sports", "Other" });
                ComboBox status = AddComboField(layout, "Status", new[] { "Upcoming", "Ongoing", "Completed" });
                DateTimePicker date = new DateTimePicker { Width = 460, Format = DateTimePickerFormat.Long, Font = new Font("Segoe UI", 9.5F) }; AddFormField(layout, "Event Date", date);
                var timeRange = new FlowLayoutPanel
                {
                    Width = 460,
                    Height = 38,
                    FlowDirection = FlowDirection.LeftToRight,
                    WrapContents = false,
                    Margin = new Padding(0, 0, 0, 4)
                };
                var startTime = new DateTimePicker
                {
                    Format = DateTimePickerFormat.Custom,
                    CustomFormat = "hh:mm tt",
                    ShowUpDown = true,
                    Width = 145,
                    Font = new Font("Segoe UI", 9.5F)
                };
                var timeSeparator = new Label
                {
                    Text = "to",
                    AutoSize = true,
                    Padding = new Padding(5, 8, 5, 0),
                    ForeColor = muted
                };
                var endTime = new DateTimePicker
                {
                    Format = DateTimePickerFormat.Custom,
                    CustomFormat = "hh:mm tt",
                    ShowUpDown = true,
                    Width = 145,
                    Font = new Font("Segoe UI", 9.5F)
                };
                timeRange.Controls.Add(startTime);
                timeRange.Controls.Add(timeSeparator);
                timeRange.Controls.Add(endTime);
                AddFormField(layout, "Event Time (Start - End)", timeRange);

                TextBox venue = AddTextField(layout, "Venue");
                TextBox organizer = AddTextField(layout, "Organizer");
                if (existing != null)
                {
                    title.Text = existing.Title; description.Text = existing.Description; category.SelectedItem = existing.Category; status.SelectedItem = existing.Status;
                    DateTime parsed; date.Value = DateTime.TryParse(existing.DateText, out parsed) ? parsed : DateTime.Today;
                    var savedTimes = (existing.TimeText ?? "").Split(new[] { " - " }, StringSplitOptions.None);
                    DateTime savedStart, savedEnd;
                    if (savedTimes.Length == 2 && DateTime.TryParse(savedTimes[0], out savedStart)
                        && DateTime.TryParse(savedTimes[1], out savedEnd))
                    {
                        startTime.Value = DateTime.Today.Add(savedStart.TimeOfDay);
                        endTime.Value = DateTime.Today.Add(savedEnd.TimeOfDay);
                    }
                    venue.Text = existing.Venue; organizer.Text = existing.Organizer;
                }
                else { category.SelectedIndex = 0; status.SelectedIndex = 0; }
                var save = ActionButton("Save Event", true, () =>
                {
                    if (String.IsNullOrWhiteSpace(title.Text) || String.IsNullOrWhiteSpace(venue.Text) || String.IsNullOrWhiteSpace(organizer.Text))
                    { MessageBox.Show("Please complete Event Title, Venue, and Organizer."); return; }

                    if (endTime.Value.TimeOfDay <= startTime.Value.TimeOfDay)
                    {
                        MessageBox.Show("End time must be later than start time. Please check the event schedule.",
                            "Invalid Event Time", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }

                    string validatedTime = startTime.Value.ToString("hh:mm tt") + " - " + endTime.Value.ToString("hh:mm tt");
                    Database.SaveEvent(new EventRow { Id = existing == null ? 0 : existing.Id, Title = title.Text.Trim(), Description = description.Text.Trim(), Category = Convert.ToString(category.SelectedItem), Status = Convert.ToString(status.SelectedItem), DateText = date.Value.ToString("yyyy-MM-dd"), TimeText = validatedTime, Venue = venue.Text.Trim(), Organizer = organizer.Text.Trim() });
                    form.DialogResult = DialogResult.OK; form.Close();
                });
                layout.Controls.Add(save);
                if (form.ShowDialog(this) == DialogResult.OK)
                {
                    if (currentPage == "dashboard") ShowDashboard(); else ShowDirectory();
                }
            }
        }

        private TextBox AddTextField(TableLayoutPanel layout, string label, bool multiline = false)
        {
            var box = new TextBox { Width = 460, Multiline = multiline, Height = multiline ? 76 : 30, Font = new Font("Segoe UI", 9.5F), Anchor = AnchorStyles.Left | AnchorStyles.Right };
            AddFormField(layout, label, box); return box;
        }
        private ComboBox AddComboField(TableLayoutPanel layout, string label, string[] items)
        {
            var box = new ComboBox { Width = 460, DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9.5F), Anchor = AnchorStyles.Left | AnchorStyles.Right };
            box.Items.AddRange(items); AddFormField(layout, label, box); return box;
        }
        private void AddFormField(TableLayoutPanel layout, string label, Control control)
        {
            var labelControl = new Label { Text = label, AutoSize = true, ForeColor = muted, Font = new Font("Segoe UI", 8.5F, FontStyle.Bold), Margin = new Padding(0, 9, 0, 4) };
            layout.Controls.Add(labelControl); layout.Controls.Add(control);
        }

        private void ShowDetails(int id)
        {
            var ev = Database.GetEvents("", "All statuses").FirstOrDefault(x => x.Id == id);
            if (ev == null) return;
            currentPage = "details";
            var page = NewPageLayout(3);
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.Controls.Add(PageHeader(ev.Title, ev.Category + "  •  " + ev.Status), 0, 0);

            var detailsPanel = new Panel { Dock = DockStyle.Top, Height = 190, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle, Padding = new Padding(20), Margin = new Padding(0, 0, 0, 18) };
            detailsPanel.Controls.Add(new Label { Text = ev.Description, Location = new Point(20, 18), Size = new Size(850, 42), Font = new Font("Segoe UI", 10F), ForeColor = muted });
            detailsPanel.Controls.Add(new Label { Text = "Date: " + ev.DateText + "     Time: " + ev.TimeText + "\nVenue: " + ev.Venue + "\nOrganizer: " + ev.Organizer + "\nAverage rating: " + ev.AverageRating.ToString("0.0") + " ★   |   Feedback: " + ev.FeedbackCount, Location = new Point(20, 72), Size = new Size(850, 95), Font = new Font("Segoe UI", 9.5F, FontStyle.Bold), ForeColor = ink });
            page.Controls.Add(detailsPanel, 0, 1);

            var feedbackPanel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
            feedbackPanel.Controls.Add(TextLabel("Student Feedback", 15, true, ink));
            var feedbackList = Database.GetFeedback(id);
            foreach (var fb in feedbackList)
            {
                var item = new Panel { Width = Math.Max(650, content.ClientSize.Width - 100), Height = 86, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle, Padding = new Padding(14), Margin = new Padding(0, 0, 0, 10) };
                item.Controls.Add(new Label { Text = (fb.IsAnonymous ? "Anonymous Student" : fb.ReviewerName) + "     " + new string('★', fb.Rating), Location = new Point(14, 10), AutoSize = true, Font = new Font("Segoe UI", 9F, FontStyle.Bold), ForeColor = blue });
                item.Controls.Add(new Label { Text = fb.Comment, Location = new Point(14, 36), Size = new Size(item.Width - 30, 38), Font = new Font("Segoe UI", 9F), ForeColor = muted });
                feedbackPanel.Controls.Add(item);
            }
            if (feedbackList.Count == 0) feedbackPanel.Controls.Add(TextLabel("No feedback submitted yet.", 9, false, muted));
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 12, 0, 0), Margin = Padding.Empty };
            buttons.Controls.Add(ActionButton("+ Submit Feedback", true, () => OpenFeedback(id)));
            buttons.Controls.Add(ActionButton("Back to Events", false, ShowDirectory));
            feedbackPanel.Controls.Add(buttons);
            page.Controls.Add(feedbackPanel, 0, 2);
        }

        private void OpenFeedback(int id)
        {
            using (var form = new Form { Text = "Submit Event Feedback", Size = new Size(480, 470), StartPosition = FormStartPosition.CenterParent, BackColor = bg, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false })
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22), ColumnCount = 1, AutoScroll = true };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); form.Controls.Add(layout);
                layout.Controls.Add(TextLabel("Your Rating (1 to 5)", 10, true, ink));
                var rating = new NumericUpDown { Minimum = 1, Maximum = 5, Value = 5, Width = 400, Font = new Font("Segoe UI", 10F) }; layout.Controls.Add(rating);
                layout.Controls.Add(TextLabel("Your Name (optional)", 9, true, muted));
                var name = new TextBox { Width = 400, Font = new Font("Segoe UI", 10F) }; layout.Controls.Add(name);
                var anonymous = new CheckBox { Text = "Submit anonymously", AutoSize = true, Font = new Font("Segoe UI", 9F) }; layout.Controls.Add(anonymous);
                layout.Controls.Add(TextLabel("Comment", 9, true, muted));
                var comment = new TextBox { Width = 400, Height = 110, Multiline = true, Font = new Font("Segoe UI", 10F) }; layout.Controls.Add(comment);
                layout.Controls.Add(ActionButton("Submit Feedback", true, () =>
                {
                    if (String.IsNullOrWhiteSpace(comment.Text)) { MessageBox.Show("Please enter a comment."); return; }
                    try
                    {
                        Database.AddFeedback(new EventFeedback { EventSqlId = id, Rating = (int)rating.Value, IsAnonymous = anonymous.Checked, ReviewerName = name.Text.Trim(), Comment = comment.Text.Trim() });
                        form.DialogResult = DialogResult.OK; form.Close();
                    }
                    catch (Exception ex) { MessageBox.Show("Could not save feedback to MongoDB.\n\n" + ex.Message, "Feedback Save Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
                }));
                if (form.ShowDialog(this) == DialogResult.OK) ShowDetails(id);
            }
        }
    }
}
