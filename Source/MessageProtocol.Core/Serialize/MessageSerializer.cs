using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace MessageProtocol.Serialize
{
    /// <summary>
    /// Static entry point for message registration, serialization, and deserialization. Generated code registers delegates and MessageIds directly from a <c>[ModuleInitializer]</c>.
    /// </summary>
    /// <remarks>
    /// Every static member here is the <see cref="ProtocolScope.Default"/> scope's member under a static name: one protocol, one
    /// MessageId space, identical bytes and fingerprints to earlier versions. To host several protocols in one process, take the
    /// scope explicitly (<c>ProtocolScope.For("billing")</c>) and register/dispatch through it — see ADR-0013.
    /// </remarks>
    public static partial class MessageSerializer
    {
        /// <summary>Looks up the class ID of a closed generic construction. Returns 0 for unregistered constructions.</summary>
        public static uint GetGenericClassId<T>() where T : IMessageSerializable<T>
        {
            return ProtocolScope.Default.GetGenericClassId<T>();
        }

        /// <summary>
        /// Fast path for registering ID messages. Fills <see cref="SerializerCache{T}"/> without reflection.
        /// </summary>
        /// <exception cref="ProtocolScopeMismatchException">Another protocol scope already owns <typeparamref name="T"/> (<c>MSGPROT101</c>).</exception>
        public static void RegisterHasIdMessage<T>(
            TypedSerializeRefAction<T> serialize,
            TypedDeserializeRefFunc<T> deserialize,
            uint messageId,
            Func<T, byte[]>? serializeBytes = null,
            Func<byte[], T>? deserializeBytes = null)
            where T : IHasIdMessageSerializable<T>
        {
            ProtocolScope.Default.RegisterHasIdMessage(serialize, deserialize, messageId, serializeBytes, deserializeBytes);
        }

        /// <summary>Reflection path for registering ID messages. Used for manually implemented types or when no delegates are supplied.</summary>
        public static void RegisterHasIdMessage<T>() where T : IHasIdMessageSerializable<T>
        {
            ProtocolScope.Default.RegisterHasIdMessage<T>();
        }

        /// <summary>Fast path for registering NonId messages.</summary>
        /// <exception cref="ProtocolScopeMismatchException">Another protocol scope already owns <typeparamref name="T"/> (<c>MSGPROT101</c>).</exception>
        public static void RegisterNonIdMessage<T>(
            TypedSerializeRefAction<T> serialize,
            TypedDeserializeRefFunc<T>? deserialize = null,
            Func<T, byte[]>? serializeBytes = null,
            Func<byte[], T>? deserializeBytes = null)
            where T : IMessageSerializable<T>
        {
            ProtocolScope.Default.RegisterNonIdMessage(serialize, deserialize, serializeBytes, deserializeBytes);
        }

        /// <summary>
        /// Registers a closed generic construction. Publishes the writer and reader under the (MessageId, ClassId) key so
        /// object dispatch works on both the sending and receiving sides.
        /// </summary>
        public static void RegisterGenericConstruction<T>(uint classId) where T : IHasIdMessageSerializable<T>
        {
            ProtocolScope.Default.RegisterGenericConstruction<T>(classId);
        }

        /// <summary>Reflection path for registering NonId messages.</summary>
        public static void RegisterNonIdMessage<T>() where T : IMessageSerializable<T>
        {
            ProtocolScope.Default.RegisterNonIdMessage<T>();
        }

        /// <summary>
        /// Registers the populate delegate <see cref="DeserializeInto{T}"/> uses to fill an existing instance. Generated
        /// types call this from their module initializer; hand-written types that want instance reuse call it explicitly.
        /// </summary>
        /// <remarks>
        /// Separate from <c>RegisterHasIdMessage</c>/<c>RegisterNonIdMessage</c> because those signatures are public API and
        /// adding a parameter would change them. A second registration of a
        /// <em>different</em> delegate is an error, like every other duplicate registration in this class — a silent swap would
        /// hand one caller's delegate to another caller's type argument.
        /// <para>
        /// Scope-free on purpose: the populate delegate is a property of the type (how to fill it), not of a MessageId space, so it
        /// lives in <see cref="SerializerCache{T}"/> and is shared by whichever scope registered the type.
        /// </para>
        /// </remarks>
        public static void RegisterPopulate<T>(TypedPopulateRefAction<T> populate)
        {
            if (populate is null) throw new ArgumentNullException(nameof(populate));

            var existing = SerializerCache<T>.Populate;
            if (existing is not null && !existing.Equals(populate))
            {
                throw new InvalidOperationException(
                    $"Type '{typeof(T).FullName}' already registered a different populate delegate.");
            }

            SerializerCache<T>.Populate = populate;
        }

        /// <summary>
        /// Reflection-based registration into the default scope. The type must implement <see cref="IMessageSerializable{T}"/> or
        /// <see cref="IHasIdMessageSerializable{T}"/>.
        /// </summary>
        public static void RegisterType(Type type)
        {
            string methodName = GetRegistrationMethodName(type);
            // Pick only the parameterless overload (to distinguish it from the delegate-taking overloads).
            var generic = typeof(MessageSerializer)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .First(m => m.Name == methodName
                            && m.IsGenericMethodDefinition
                            && m.GetParameters().Length == 0)
                .MakeGenericMethod(type);
            try
            {
                generic.Invoke(null, null);
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                throw tie.InnerException;
            }
        }

        /// <summary>
        /// Validates that <paramref name="type"/> is a registerable message type and returns the name of the parameterless
        /// registration overload it needs. Shared by <see cref="RegisterType"/> (default scope) and
        /// <see cref="ProtocolScope.RegisterType"/> (any scope), so both reject the same shapes with the same text.
        /// </summary>
        internal static string GetRegistrationMethodName(Type type)
        {
            if (type is null) throw new ArgumentNullException(nameof(type));
            if (type.IsGenericTypeDefinition)
            {
                throw new ArgumentException($"Open generic type '{type.FullName}' cannot be registered.", nameof(type));
            }

            var iHasId = type.GetInterfaces().FirstOrDefault(i =>
                i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IHasIdMessageSerializable<>));

            var iMessage = type.GetInterfaces().FirstOrDefault(i =>
                i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IMessageSerializable<>));

            if (iHasId == null && iMessage == null)
            {
                throw new InvalidOperationException(
                    $"Type '{type.FullName}' does not implement 'IMessageSerializable<{type.Name}>'. " +
                    $"This usually means the source generator (MessageProtocol.CodeGenerator) did not generate the required partial class implementation.");
            }

            return iHasId != null ? nameof(RegisterHasIdMessage) : nameof(RegisterNonIdMessage);
        }

        /// <summary>
        /// Runs the module initializer of <paramref name="assembly"/> now, instead of waiting for the CLR's lazy trigger.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Generated messages register themselves from an <c>[ModuleInitializer]</c>, and the CLR runs a module initializer lazily -
        /// just before the first method execution or the first static field access in that assembly, not when the assembly is loaded.
        /// A receive-only process (for example a server that references the protocol assembly only through <c>typeof</c> while building
        /// its handler table) therefore meets its first client frame with an empty dispatch table and fails with
        /// <see cref="KeyNotFoundException"/> ("not registered"). The send side recovers lazily through <see cref="RegisterType"/>
        /// because it always has the concrete type; the receive side has only an id read off the wire and needs this entry point.
        /// </para>
        /// <para>
        /// Calling it once at startup is enough; calling it again is safe. A module initializer runs at most once, so a repeated call
        /// (or a call after the lazy trigger already fired) returns immediately instead of registering twice - a second real
        /// registration of the same types would fail with "already registered".
        /// </para>
        /// <para>
        /// This method adds no catch/rethrow layer of its own, but the CLR still wraps an exception that escapes the module
        /// constructor: a failing registration (for example a MessageId conflict between two protocol assemblies) surfaces as
        /// <see cref="TypeInitializationException"/> with the original exception as <see cref="Exception.InnerException"/> - the same
        /// shape the lazy module-initializer path produces (Known-Issues KI-27). Inspect the inner exception for the real cause.
        /// </para>
        /// <para>
        /// Scope-neutral: the registrations it runs go to whatever scope their generated code names, so one call at startup
        /// initializes every protocol assembly the process references.
        /// </para>
        /// </remarks>
        /// <param name="assembly">Assembly whose module initializer should run - typically any assembly that declares messages or [GenericMessage] constructions.
        /// Pass only assemblies you trust: this runs their module constructor, i.e. their initialization code.</param>
        /// <exception cref="ArgumentNullException"><paramref name="assembly"/> is <see langword="null"/>.</exception>
        /// <exception cref="TypeInitializationException">
        /// The module initializer threw — the original exception is <see cref="Exception.InnerException"/>.
        /// </exception>
        public static void RegisterAssembly(Assembly assembly)
        {
            if (assembly is null) throw new ArgumentNullException(nameof(assembly));

            // The compiler puts every [ModuleInitializer] body into the module's <Module>..cctor, so running the module constructor
            // executes the generated registrations. Available on both target frameworks (netstandard2.1 and net6.0).
            RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
        }
    }
}
