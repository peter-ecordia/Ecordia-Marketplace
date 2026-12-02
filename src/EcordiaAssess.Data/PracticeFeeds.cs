using System.IO.Compression;
using System.Text;

namespace EcordiaAssess.Data;

/// <summary>
/// Practice copies of the national feeds, served on development copies at /dev/registers/* so the nightly routines
/// can be tried (launch incentives, spec 5). They include the awkward cases: a standard with two versions, one closed
/// to new starts, an aim regulated before it starts operating (choosable), and one not started yet (not choosable).
/// The real feeds' layouts must be checked against these settings before the routines are switched on.
/// </summary>
public static class PracticeFeeds
{
    public static string StandardsJson() => """
        [
          { "referenceNumber": "PR0001", "title": "Adult care worker (practice)", "level": 2, "version": "1.0", "status": "Approved for delivery" },
          { "referenceNumber": "PR0002", "title": "Lead adult care worker (practice)", "level": 3, "version": "1.0", "status": "Approved for delivery" },
          { "referenceNumber": "PR0003", "title": "Team leader or supervisor (practice)", "level": 3, "version": "1.0", "status": "Retired" },
          { "referenceNumber": "PR0003", "title": "Team leader or supervisor (practice)", "level": 3, "version": "1.2", "status": "Approved for delivery" },
          { "referenceNumber": "PR0004", "title": "Customer service practitioner (practice)", "level": 2, "version": "1.1", "status": "Approved for delivery" },
          { "referenceNumber": "PR0005", "title": "Early years educator (practice)", "level": 3, "version": "1.0", "status": "Approved for delivery" },
          { "referenceNumber": "PR0006", "title": "Business administrator (practice)", "level": 3, "version": "1.0", "status": "Approved for delivery" },
          { "referenceNumber": "PR0007", "title": "Hospitality team member (practice)", "level": 2, "version": "1.1", "status": "Approved for delivery" },
          { "referenceNumber": "PR0008", "title": "Retail manager (practice)", "level": 4, "version": "1.0", "status": "Withdrawn" }
        ]
        """;

    public static string LarsCsv() => """
        LearnAimRef,LearnAimRefTitle,NotionalNVQLevelv2,AwardOrgCode,SectorSubjectAreaTier2,EffectiveFrom
        P0000001,Certificate in Health and Social Care (practice),2,PRACTICE-AB,Health and Social Care,2020-09-01
        P0000002,Diploma in Care (practice),3,PRACTICE-AB,Health and Social Care,2020-09-01
        P0000003,Award in Education and Training (practice),3,PRACTICE-AB,Teaching and Lecturing,2019-09-01
        P0000004,Certificate in Assessing Vocational Achievement (practice),3,PRACTICE-AB,Teaching and Lecturing,2019-09-01
        P0000005,"Diploma in Future Care Skills, regulated early (practice)",3,PRACTICE-AB,Health and Social Care,2027-09-01
        P0000006,Certificate in Not Yet Started (practice),2,PRACTICE-AB,Health and Social Care,2027-09-01
        """;

    public static byte[] LarsZip()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            using var w = new StreamWriter(zip.CreateEntry("LearningDelivery.csv").Open(), new UTF8Encoding(true));
            w.Write(LarsCsv());
        }
        return ms.ToArray();
    }

    public static string OfqualCsv() => """
        Qualification Number,Qualification Title,Regulation Start Date
        P00/0000/5,Diploma in Future Care Skills (practice),01/06/2026
        """;
}
