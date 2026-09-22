namespace Hbs.Core.Protocol
{
    public enum FieldType
    {
        Int32,
        Int64,
        UInt24,
        UInt16,
        Bool,
        String,
        NullString,
        ByteArrayHex,
        VInt,
        RawByte,
        /// <summary>i32 count, then per command: i32 id + raw hex body. Text format: one "&lt;id&gt;,&lt;hexbody&gt;" per line.</summary>
        Commands
    }
}
