namespace SharpS3.Models
{
    using System;
    using System.Xml.Serialization;

    /// <summary>
    /// Retention status of a resource.
    /// </summary>
    [XmlRoot(ElementName = "Retention", IsNullable = true)]
    public class Retention
    {
        #region Public-Members

        /// <summary>
        /// Retention mode.
        /// Valid values are null, GOVERNANCE, COMPLIANCE.
        /// </summary>
        [XmlElement(ElementName = "Mode")]
        public RetentionModeEnum Mode { get; set; } = RetentionModeEnum.None;

        /// <summary>Event hold is not supported by the built-in backends.</summary>
        [XmlElement(ElementName = "EventHold")]
        public string? EventHold { get; set; }

        /// <summary>Event hold duration is not supported by the built-in backends.</summary>
        [XmlElement(ElementName = "EventHoldDuration")]
        public EventHoldDuration? EventHoldDuration { get; set; }

        /// <summary>
        /// Date upon which the resource shall no longer be retained.
        /// </summary>
        [XmlElement(ElementName = "RetainUntilDate", IsNullable = true)]
        public DateTime? RetainUntilDate
        {
            get => _RetainUntilDate;
            set
            {
                if (value != null) _RetainUntilDate = value.Value.Kind == DateTimeKind.Local
                    ? value.Value.ToUniversalTime()
                    : DateTime.SpecifyKind(value.Value, DateTimeKind.Utc);
                else _RetainUntilDate = null;
            }
        }

        #endregion

        #region Private-Members

        private DateTime? _RetainUntilDate = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public Retention()
        {

        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="mode">Mode.  Valid values are null, GOVERNANCE, COMPLIANCE.</param>
        /// <param name="retainUntilDate">Retain until.</param>
        public Retention(RetentionModeEnum mode, DateTime? retainUntilDate)
        {
            Mode = mode;
            RetainUntilDate = retainUntilDate;
        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
}
