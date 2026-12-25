using Glazor.Misc;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Glazor.Tests")]

// Here until 1.1.6: an assembly built with that version still finds them
[assembly: TypeForwardedTo(typeof(OnDiskChunkedList))]
[assembly: TypeForwardedTo(typeof(OnDiskChunkedList<>))]
[assembly: TypeForwardedTo(typeof(MessagePackConf))]
[assembly: TypeForwardedTo(typeof(XDateTimeFormatter))]
[assembly: TypeForwardedTo(typeof(XDateTimeArrayFormatter))]
[assembly: TypeForwardedTo(typeof(XDateTimeResolver))]
