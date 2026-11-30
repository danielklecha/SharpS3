namespace SharpS3.Storage.CallbackStorage;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpS3.Exceptions;
using SharpS3.Models;
using SharpS3.Protocol;
using SharpS3.Storage;

internal sealed class CapabilityOperations(CallbackProviderContext context) : IS3StorageCapabilities
{
    public S3StorageCapabilities Capabilities => context.Capabilities;
}
