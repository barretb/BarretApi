namespace BarretApi.Core.Models;

public sealed record EmailReport(string Subject, IReadOnlyList<ReportSection> Sections, bool ReconnectLinkedIn = false);

public sealed record ReportSection(string Heading, IReadOnlyList<string> Lines);
