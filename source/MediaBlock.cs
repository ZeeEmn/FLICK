using System.Buffers;
using System.Runtime.InteropServices;

namespace Flick;

// One piece of encoded video, held outside the .NET heap so its memory goes back to
// Windows as soon as it leaves the replay. A save adds a reference while it writes.
// Every owner must call Release; there is deliberately no finalizer behind a live span.
internal sealed unsafe class MediaBlock : MemoryManager<byte>
{
    private byte* data;
    private int references=1;
    internal int Length {get;}

    internal MediaBlock(int length){Length=length;data=(byte*)NativeMemory.Alloc((nuint)length);}

    internal MediaBlock AddReference(){Interlocked.Increment(ref references);return this;}
    internal void Release()
    {
        if(Interlocked.Decrement(ref references)!=0)return;
        NativeMemory.Free(data);
        data=null;
    }

    public override Span<byte> GetSpan()
    {
        ObjectDisposedException.ThrowIf(data is null,this);
        return new(data,Length);
    }
    public override MemoryHandle Pin(int elementIndex=0)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)elementIndex,(uint)Length);
        ObjectDisposedException.ThrowIf(data is null,this);
        return new(data+elementIndex);
    }
    public override void Unpin(){}
    protected override void Dispose(bool disposing){}
}
