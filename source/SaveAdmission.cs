namespace Flick;
// Allows one save at a time without blocking the interface.
internal sealed class SaveAdmission
{
    private int active;
    internal bool TryEnter()=>Interlocked.CompareExchange(ref active,1,0)==0;
    internal void Exit()=>Volatile.Write(ref active,0);
}
