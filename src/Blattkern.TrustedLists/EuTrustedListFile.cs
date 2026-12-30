namespace Blattkern.TrustedLists;

/// <summary>A trusted list as an XML file. It is not verified until <see cref="EuTrustedLists.Open"/> reads it.</summary>
/// <param name="Name">A name that you recognize, such as <c>DE.xml</c>. It does not affect the result.</param>
/// <param name="Content">The bytes exactly as published.</param>
public sealed record EuTrustedListFile(string Name, ReadOnlyMemory<byte> Content);

/// <summary>How to verify the lists.</summary>
public sealed record EuTrustedListOptions
{
    /// <summary>The DER-encoded certificates that can sign the European Commission's list of trusted lists. By default these are
    /// <see cref="EuTrustedLists.OfficialJournalCertificates"/>. Replace them after a newer publication in the Official Journal
    /// if you cannot update this package.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> ListOfListsCertificates { get; init; } = EuTrustedLists.OfficialJournalCertificates;

    /// <summary>The time at which the lists must not have expired. By default this is the current time. Set it to get the same result from
    /// saved lists every time.</summary>
    public DateTimeOffset? Time { get; init; }

    /// <summary>Whether to use lists that have expired. Such a list can lack the news that a service lost its status.</summary>
    public bool AcceptExpiredLists { get; init; }
}

/// <summary>Whether a list can be used.</summary>
public enum EuTrustedListStatus
{
    /// <summary>There is no file for this list.</summary>
    Missing,
    /// <summary>The list is signed by the body that is responsible for it, and it is current.</summary>
    Verified,
    /// <summary>The list is genuine, but its publisher should have replaced it by now.</summary>
    Expired,
    /// <summary>The list was changed, or its signature is damaged.</summary>
    InvalidSignature,
    /// <summary>The list is signed with a certificate that is not announced for it. For the list of trusted lists, a newer publication in
    /// the Official Journal or a missing pivot list can be the reason.</summary>
    UnknownSigner,
    /// <summary>The signature uses an algorithm or a form that this package does not support.</summary>
    UnsupportedSignature,
    /// <summary>The list uses another version of the format than 6.</summary>
    UnsupportedVersion,
    /// <summary>The file is not a readable trusted list.</summary>
    Unreadable
}

/// <summary>One list and whether it can be used.</summary>
public sealed record EuTrustedListInfo
{
    internal EuTrustedListInfo() { }

    /// <summary>The country as the lists name it, such as <c>DE</c>. Greece is <c>EL</c> and the United Kingdom <c>UK</c>. The list of trusted
    /// lists is <c>EU</c>.</summary>
    public required string Territory { get; init; }

    /// <summary>Whether the list can be used.</summary>
    public EuTrustedListStatus Status { get; internal init; }

    /// <summary>Why <see cref="Status"/> is not <see cref="EuTrustedListStatus.Verified"/>, otherwise null.</summary>
    public string? Message { get; internal init; }

    /// <summary>The name of the file that was used, or of the newest one if none can be used. Null if there is no file.</summary>
    public string? FileName { get; internal init; }

    /// <summary>Where the list is published, or null if that is unknown.</summary>
    public string? Location { get; internal init; }

    /// <summary>When the list was issued. Do not rely on it unless the list is verified or expired.</summary>
    public DateTimeOffset? IssueDate { get; internal init; }

    /// <summary>When the next issue is due. Null if unknown, or if the list was closed. A closed list says nothing about the time after
    /// <see cref="IssueDate"/>.</summary>
    public DateTimeOffset? NextUpdate { get; internal init; }

    /// <summary>The number of this issue. It grows with every issue.</summary>
    public long? SequenceNumber { get; internal init; }
}
