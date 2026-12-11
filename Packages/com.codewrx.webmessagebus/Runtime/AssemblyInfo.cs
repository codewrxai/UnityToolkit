using System.Runtime.CompilerServices;

// The Play Mode tests swap the transport and read the envelope codec, which stay internal to the package.
[assembly: InternalsVisibleTo("Codewrx.WebMessageBus.Tests")]
