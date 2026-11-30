namespace SharpS3.Models;

using System.Xml.Serialization;

/// <summary>Bucket Object Lock configuration.</summary>
[XmlRoot(ElementName = "ObjectLockConfiguration")]
public class ObjectLockConfiguration
{
    /// <summary>Object Lock status, which must be Enabled.</summary>
    [XmlElement(ElementName = "ObjectLockEnabled")]
    public string ObjectLockEnabled { get; set; } = string.Empty;

    /// <summary>Optional default retention rule for new versions.</summary>
    [XmlElement(ElementName = "Rule")]
    public ObjectLockRule? Rule { get; set; }
}

/// <summary>Bucket Object Lock rule.</summary>
public class ObjectLockRule
{
    /// <summary>Default retention to apply to new versions.</summary>
    [XmlElement(ElementName = "DefaultRetention")]
    public DefaultRetention? DefaultRetention { get; set; }
}

/// <summary>Default retention mode and duration.</summary>
public class DefaultRetention
{
    /// <summary>Retention mode.</summary>
    [XmlElement(ElementName = "Mode")]
    public RetentionModeEnum Mode { get; set; }

    /// <summary>Retention duration in days, mutually exclusive with years.</summary>
    [XmlElement(ElementName = "Days")]
    public int? Days { get; set; }

    /// <summary>Retention duration in years, mutually exclusive with days.</summary>
    [XmlElement(ElementName = "Years")]
    public int? Years { get; set; }

    /// <summary>Default event hold is not supported by the built-in backends.</summary>
    [XmlElement(ElementName = "DefaultEventHold")]
    public EventHoldDuration? DefaultEventHold { get; set; }
}

/// <summary>Event hold duration in days or years.</summary>
public class EventHoldDuration
{
    /// <summary>Number of days.</summary>
    [XmlElement(ElementName = "Days")]
    public int? Days { get; set; }

    /// <summary>Number of years.</summary>
    [XmlElement(ElementName = "Years")]
    public int? Years { get; set; }
}
