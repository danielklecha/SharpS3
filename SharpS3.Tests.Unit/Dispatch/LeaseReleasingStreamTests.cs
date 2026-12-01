namespace SharpS3.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpS3.Dispatch;

[TestClass]
public class LeaseReleasingStreamTests
{
    [TestMethod]
    public void Dispose_ReleasesLeasesAndDisposesInner()
    {
        var lease1 = new TrackingLease();
        var lease2 = new TrackingLease();
        var inner = new MemoryStream(new byte[] { 1, 2, 3 });
        var leases = new List<IDisposable> { lease1, lease2 };
        var stream = new LeaseReleasingStream(inner, leases);

        stream.Dispose();

        ((TrackingLease)lease1).Disposed.Should().BeTrue();
        ((TrackingLease)lease2).Disposed.Should().BeTrue();
        inner.CanRead.Should().BeFalse();
    }

    [TestMethod]
    public void Read_Passthrough()
    {
        var inner = new MemoryStream(new byte[] { 1, 2, 3 });
        var stream = new LeaseReleasingStream(inner, new List<IDisposable>());
        var buf = new byte[3];
        stream.Read(buf, 0, 3).Should().Be(3);
        buf.Should().BeEquivalentTo(new byte[] { 1, 2, 3 });
    }

    [TestMethod]
    public async Task ReadAsync_Passthrough()
    {
        var inner = new MemoryStream(new byte[] { 1, 2, 3 });
        var stream = new LeaseReleasingStream(inner, new List<IDisposable>());
        var buf = new byte[3];
        (await stream.ReadAsync(buf, 0, 3)).Should().Be(3);
        buf.Should().BeEquivalentTo(new byte[] { 1, 2, 3 });
    }

    [TestMethod]
    public void CanRead_ReturnsInnerCanRead()
    {
        var stream = new LeaseReleasingStream(new MemoryStream(), new List<IDisposable>());
        stream.CanRead.Should().BeTrue();
    }

    [TestMethod]
    public void CanSeek_ReturnsInnerCanSeek()
    {
        var stream = new LeaseReleasingStream(new MemoryStream(), new List<IDisposable>());
        stream.CanSeek.Should().BeTrue();
    }

    [TestMethod]
    public void CanWrite_IsFalse()
    {
        var stream = new LeaseReleasingStream(Stream.Null, new List<IDisposable>());
        stream.CanWrite.Should().BeFalse();
    }

    [TestMethod]
    public void Length_Passthrough()
    {
        var stream = new LeaseReleasingStream(new MemoryStream(new byte[] { 1, 2, 3 }), new List<IDisposable>());
        stream.Length.Should().Be(3);
    }

    [TestMethod]
    public void Position_GetAndSet_Passthrough()
    {
        var inner = new MemoryStream(new byte[] { 1, 2, 3 });
        var stream = new LeaseReleasingStream(inner, new List<IDisposable>());
        stream.Position.Should().Be(0);
        stream.Position = 1;
        stream.Position.Should().Be(1);
    }

    [TestMethod]
    public void Flush_Passthrough()
    {
        var inner = new MemoryStream();
        var stream = new LeaseReleasingStream(inner, new List<IDisposable>());
        stream.Invoking(s => s.Flush()).Should().NotThrow();
    }

    [TestMethod]
    public void CopyToAsync_Passthrough()
    {
        var inner = new MemoryStream(new byte[] { 1, 2, 3 });
        var stream = new LeaseReleasingStream(inner, new List<IDisposable>());
        var dest = new MemoryStream();
        stream.CopyToAsync(dest).GetAwaiter().GetResult();
        dest.ToArray().Should().BeEquivalentTo(new byte[] { 1, 2, 3 });
    }

    [TestMethod]
    public void Seek_ThrowsNotSupported()
    {
        var stream = new LeaseReleasingStream(new NonSeekableStream(), new List<IDisposable>());
        var act = () => stream.Seek(0, SeekOrigin.Begin);
        act.Should().Throw<NotSupportedException>();
    }

    [TestMethod]
    public void SetLength_ThrowsNotSupported()
    {
        var stream = new LeaseReleasingStream(Stream.Null, new List<IDisposable>());
        var act = () => stream.SetLength(1);
        act.Should().Throw<NotSupportedException>();
    }

    [TestMethod]
    public void Write_ThrowsNotSupported()
    {
        var stream = new LeaseReleasingStream(Stream.Null, new List<IDisposable>());
        var act = () => stream.Write(new byte[] { 1 }, 0, 1);
        act.Should().Throw<NotSupportedException>();
    }

    [TestMethod]
    public void Constructor_NullInner_ThrowsArgumentNullException()
    {
        var act = () => new LeaseReleasingStream(null!, new List<IDisposable>());
        act.Should().Throw<ArgumentNullException>();
    }

    [TestMethod]
    public void Constructor_NullLeases_ThrowsArgumentNullException()
    {
        var act = () => new LeaseReleasingStream(Stream.Null, null!);
        act.Should().Throw<ArgumentNullException>();
    }

    private sealed class TrackingLease : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private sealed class NonSeekableStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
