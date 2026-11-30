namespace SharpS3.Storage.MemoryStorage;

using System.Linq;

internal static class InMemoryObjectVersions
{
    public static ObjectVersionEntry? Find(StoredObject storedObject, string? versionId)
    {
        if (string.IsNullOrEmpty(versionId))
            return storedObject.Versions.FirstOrDefault();

        return storedObject.Versions.FirstOrDefault(version => version.VersionId == versionId);
    }

    public static void Add(StoredObject storedObject, ObjectVersionEntry version)
    {
        if (version.VersionId == "null")
            storedObject.Versions.RemoveAll(entry => entry.VersionId == "null");
        storedObject.Versions.Insert(0, version);
        if (!version.IsDeleteMarker)
        {
            // A new object replaces the previous object's tags and ACL (S3 semantics).
            storedObject.Tags = version.Tags;
            storedObject.Acl = version.Acl;
        }
    }
}
