namespace SharpS3.Models
{
    using System;
    using System.Xml.Serialization;

    /// <summary>
    /// CSV input serialization.
    /// </summary>
    /// <remarks>
    /// This class is not used in production code. SelectObjectContent not implemented.
    /// Kept for potential future use or external consumers.
    /// </remarks>
    [XmlRoot(ElementName = "CSV")]
    public class CsvInputSerialization
    {
        #region Public-Members

        /// <summary>
        /// Allow quoted record delimiter.
        /// </summary>
        [XmlElement(ElementName = "AllowQuotedRecordDelimiter")]
        public bool AllowQuotedRecordDelimiter { get; set; } = true;

        /// <summary>
        /// Comments.
        /// </summary>
        [XmlElement(ElementName = "Comments", IsNullable = true)]
        public string Comments { get; set; } = null!;

        /// <summary>
        /// Field delimiter.
        /// </summary>
        [XmlElement(ElementName = "FieldDelimiter", IsNullable = true)]
        public string FieldDelimiter { get; set; } = null!;

        /// <summary>
        /// File header info.
        /// </summary>
        [XmlElement(ElementName = "FileHeaderInfo")]
        public FileHeaderInfoEnum FileHeaderInfo { get; set; } = FileHeaderInfoEnum.NONE;

        /// <summary>
        /// Quote character.
        /// </summary>
        [XmlElement(ElementName = "QuoteCharacter", IsNullable = true)]
        public string QuoteCharacter { get; set; } = null!;

        /// <summary>
        /// Quote escape character.
        /// </summary>
        [XmlElement(ElementName = "QuoteEscapeCharacter", IsNullable = true)]
        public string QuoteEscapeCharacter { get; set; } = null!;

        /// <summary>
        /// Record delimiter.
        /// </summary>
        [XmlElement(ElementName = "RecordDelimiter", IsNullable = true)]
        public string RecordDelimiter { get; set; } = null!;

        #endregion

        #region Private-Members

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CsvInputSerialization()
        {

        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
}
