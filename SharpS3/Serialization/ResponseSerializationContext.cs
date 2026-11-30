namespace SharpS3.Serialization;

using System;
using System.Threading;

/// <summary>
/// Per-async-context request details consulted by the S3 models while S3Server serializes a response, so the XML can take the
/// shape Amazon S3 uses for that request (ListObjects v1 versus v2, owner omission, DeleteObjects quiet mode) without
/// modifying the objects returned by callbacks.  Uses AsyncLocal so values flow correctly across await boundaries.
/// Outside a scope, every flag has its default value and the models serialize exactly as they did before.
/// </summary>
internal static class ResponseSerializationContext
{
        #region Internal-Members

        /// <summary>
        /// ListObjects version for the response being serialized: 1, 2, or 0 when not serializing a listing.
        /// </summary>
        internal static int ListType
        {
            get { return _ListType.Value; }
        }

        /// <summary>
        /// True to omit Owner from listed objects (ListObjectsV2 without fetch-owner=true).
        /// </summary>
        internal static bool SuppressListOwner
        {
            get { return _SuppressListOwner.Value; }
        }

        /// <summary>
        /// True to omit Deleted entries from a DeleteResult (DeleteObjects with Quiet set to true).
        /// </summary>
        internal static bool DeleteQuiet
        {
            get { return _DeleteQuiet.Value; }
        }

        #endregion

        #region Private-Members

        private static readonly AsyncLocal<int> _ListType = new();
        private static readonly AsyncLocal<bool> _SuppressListOwner = new();
        private static readonly AsyncLocal<bool> _DeleteQuiet = new();

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run a serialization with the supplied flags set, restoring the previous values afterward.
        /// </summary>
        /// <param name="listType">ListObjects version, or 0.</param>
        /// <param name="suppressListOwner">Omit Owner from listed objects.</param>
        /// <param name="deleteQuiet">Omit Deleted entries.</param>
        /// <param name="serialize">Serialization to run.  Cannot be null.</param>
        /// <returns>Serialized XML.</returns>
        internal static string Run(int listType, bool suppressListOwner, bool deleteQuiet, Func<string> serialize)
        {
            if (serialize == null)
                throw new ArgumentNullException(nameof(serialize));

            int priorListType = _ListType.Value;
            bool priorSuppress = _SuppressListOwner.Value;
            bool priorQuiet = _DeleteQuiet.Value;

            _ListType.Value = listType;
            _SuppressListOwner.Value = suppressListOwner;
            _DeleteQuiet.Value = deleteQuiet;

            try
            {
                return serialize();
            }
            finally
            {
                _ListType.Value = priorListType;
                _SuppressListOwner.Value = priorSuppress;
                _DeleteQuiet.Value = priorQuiet;
            }
        }

        #endregion
    }
