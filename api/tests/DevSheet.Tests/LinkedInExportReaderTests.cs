using System.IO.Compression;
using System.Text;
using DevSheet.Application.Import;
using DevSheet.Domain.Entities;

namespace DevSheet.Tests;

public class CsvTests
{
    [Fact]
    public void Quotes_commas_line_breaks_and_a_bom_are_read()
    {
        var rows = Csv.Parse("﻿a,b\r\n\"x, y\",\"line 1\nline \"\"2\"\"\"\r\n\r\nlast,");
        Assert.Equal([["a", "b"], ["x, y", "line 1\nline \"2\""], ["last", ""]], rows);
    }

    [Fact]
    public void Records_match_headers_case_insensitively_and_skip_notes_above_the_header()
    {
        var records = Csv.Records("Notes:\n\"Some text, quoted\"\n\n first name ,Last Name\nVera,Testova\nShort", "First Name");
        Assert.Equal("Vera", records[0]["FIRST NAME"]);
        Assert.Equal("Short", records[1]["first name"]);
        Assert.False(records[1].ContainsKey("Last Name"));
        Assert.Empty(Csv.Records("a,b\n1,2", "First Name"));
    }
}

public class LinkedInExportReaderTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LinkedIn");

    /// <summary>The fixture files zipped as LinkedIn does, optionally under a folder and with extra entries.</summary>
    internal static MemoryStream Zip(string? folder = null, Action<ZipArchive>? extra = null, Func<string, bool>? include = null)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in Directory.GetFiles(Fixtures).Where(f => include?.Invoke(Path.GetFileName(f)) ?? true))
                zip.CreateEntryFromFile(file, (folder is null ? "" : folder + "/") + Path.GetFileName(file));
            extra?.Invoke(zip);
        }
        memory.Position = 0;
        return memory;
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        w.Write(text);
    }

    [Fact]
    public void Reads_every_section_of_the_fixture_export()
    {
        var x = LinkedInExportReader.Read(Zip());

        Assert.Equal(new LinkedInProfile("Vera Testova", "Backend developer, .NET and PostgreSQL", "I build APIs.\nSecond line, with a comma.",
            "Plovdiv, Bulgaria", "https://vera.example.test", "vera@example.test"), x.Profile);

        Assert.Equal(2, x.Positions.Count);
        Assert.Equal(new LinkedInPosition("Rila Freight", "Backend developer", "Plovdiv, Bulgaria", new(2024, 3, 1), null,
            "Shipment tracking API.\nSaid \"fast\" twice."), x.Positions[0]);
        Assert.Equal((new DateOnly(2022, 7, 1), new DateOnly(2024, 2, 1)), (x.Positions[1].Start, x.Positions[1].End));

        Assert.Equal(new LinkedInEducation("Технически университет – Пловдив", "Бакалавър", "", new(2018, 1, 1), new(2022, 1, 1)), x.Education[0]);
        Assert.Equal(new LinkedInEducation("Example Online School", "", "", null, null), x.Education[1]);

        Assert.Equal(["C#", "reactjs", "Team leadership"], x.Skills);

        Assert.Equal(new LinkedInCertification("Azure Developer Associate", "Microsoft", new(2024, 2, 4), "https://learn.example.test/cert/123"), x.Certifications[0]);
        Assert.Equal(new LinkedInCertification("Old Thing", "Nobody", null, ""), x.Certifications[1]);

        Assert.Equal([
            new LinkedInLanguage("Bulgarian", "Native or bilingual proficiency", true, null),
            new LinkedInLanguage("English", "Full professional proficiency", false, CefrLevel.C1),
            new LinkedInLanguage("German", "Elementary proficiency", false, CefrLevel.A2),
            new LinkedInLanguage("Spanish", "", false, null),
        ], x.Languages);

        Assert.Equal(new LinkedInProject("Trail maps", "Offline hiking maps", "https://trails.example.test", new(2023, 1, 1), new(2023, 1, 1)), x.Projects.Single());

        // Connections.csv is in the archive but never read.
        Assert.Equal(["Certifications.csv", "Education.csv", "Email Addresses.csv", "Languages.csv", "Positions.csv", "Profile.csv", "Projects.csv", "Skills.csv"], x.FilesRead);
    }

    [Theory]
    [InlineData("Mar 2021", 2021, 3, 1)]
    [InlineData("March 2021", 2021, 3, 1)]
    [InlineData("Mar 4, 2021", 2021, 3, 4)]
    [InlineData("4 Mar 2021", 2021, 3, 4)]
    [InlineData("2021", 2021, 1, 1)]
    [InlineData("2021-03-04", 2021, 3, 4)]
    public void Dates_in_linkedins_formats(string value, int y, int m, int d) =>
        Assert.Equal(new DateOnly(y, m, d), LinkedInExportReader.Date(value));

    [Theory]
    [InlineData("")]
    [InlineData("Present")]
    [InlineData("13/2021")]
    public void Anything_else_is_no_date(string value) => Assert.Null(LinkedInExportReader.Date(value));

    [Fact]
    public void Files_in_a_folder_are_found_by_name_and_paths_are_never_used()
    {
        var x = LinkedInExportReader.Read(Zip("Basic_LinkedInDataExport_11-27-2026", zip => Add(zip, "../../Skills.csv", "Name\nShould not win")));
        Assert.Equal(["C#", "reactjs", "Team leadership"], x.Skills.Take(3));
        Assert.Equal(2, x.Positions.Count);
    }

    [Fact]
    public void A_partial_export_reads_what_is_there()
    {
        var x = LinkedInExportReader.Read(Zip(include: f => f == "Positions.csv"));
        Assert.Null(x.Profile);
        Assert.Empty(x.Skills);
        Assert.Equal(["Positions.csv"], x.FilesRead);
    }

    [Fact]
    public void Not_a_zip_is_refused_with_a_clear_message()
    {
        var e = Assert.Throws<ImportFileException>(() => LinkedInExportReader.Read(new MemoryStream(Encoding.UTF8.GetBytes("Name\nC#"))));
        Assert.Contains("not a ZIP", e.Message);
    }

    [Fact]
    public void A_zip_without_linkedin_files_is_refused()
    {
        var e = Assert.Throws<ImportFileException>(() => LinkedInExportReader.Read(Zip(include: f => f == "Connections.csv")));
        Assert.Contains("none of the files", e.Message);
    }

    [Fact]
    public void An_upload_over_10_mb_is_refused_before_it_is_opened()
    {
        var e = Assert.Throws<ImportFileException>(() => LinkedInExportReader.Read(new MemoryStream(new byte[ImportFiles.MaxUploadBytes + 1])));
        Assert.Contains("larger than 10 MB", e.Message);
    }

    [Fact]
    public void A_zip_bomb_is_stopped_while_unpacking()
    {
        // 30 MB of the same byte packs into a few kB.
        using var bomb = Zip(include: _ => false, extra: zip =>
        {
            using var s = zip.CreateEntry("Positions.csv", CompressionLevel.SmallestSize).Open();
            var chunk = new byte[1024 * 1024];
            Array.Fill(chunk, (byte)'a');
            for (var i = 0; i < 30; i++) s.Write(chunk);
        });
        Assert.True(bomb.Length < 200_000);

        var e = Assert.Throws<ImportFileException>(() => LinkedInExportReader.Read(bomb));
        Assert.Contains("too large once unpacked", e.Message);
    }

    [Fact]
    public void Too_many_entries_is_refused()
    {
        using var many = Zip(include: _ => false, extra: zip =>
        {
            for (var i = 0; i <= ImportFiles.MaxEntries; i++) zip.CreateEntry($"f{i}.txt");
        });
        Assert.Throws<ImportFileException>(() => LinkedInExportReader.Read(many));
    }
}
