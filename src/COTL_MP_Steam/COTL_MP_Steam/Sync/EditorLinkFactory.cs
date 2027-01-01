using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;

namespace COTL_MP_Steam.Sync;

internal static class EditorLinkFactory
{
	public static object Build(Type contract)
	{
		AssemblyName assemblyName = new AssemblyName("COTL_MP_Steam.EditorLink");
		TypeBuilder typeBuilder = AssemblyBuilder.DefineDynamicAssembly(assemblyName, AssemblyBuilderAccess.Run).DefineDynamicModule(assemblyName.Name).DefineType("MpEditorLink", TypeAttributes.Public | TypeAttributes.Sealed, typeof(object), new Type[1] { contract });
		typeBuilder.DefineDefaultConstructor(MethodAttributes.Public);
		List<MethodInfo> list = new List<MethodInfo>(contract.GetMethods());
		Type[] interfaces = contract.GetInterfaces();
		foreach (Type type in interfaces)
		{
			list.AddRange(type.GetMethods());
		}
		foreach (MethodInfo item in list)
		{
			string name = ((item.IsSpecialName && item.Name.StartsWith("get_")) ? item.Name.Substring(4) : item.Name);
			Type[] array = Array.ConvertAll(item.GetParameters(), (ParameterInfo p) => p.ParameterType);
			MethodInfo method = typeof(EditorLinkTarget).GetMethod(name, BindingFlags.Static | BindingFlags.Public, null, array, null);
			if (method == null || method.ReturnType != item.ReturnType)
			{
				throw new MissingMethodException("the editor contract asks for " + item.Name + ", which this build does not provide");
			}
			MethodBuilder methodBuilder = typeBuilder.DefineMethod(item.Name, MethodAttributes.Public | MethodAttributes.Final | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.VtableLayoutMask, item.ReturnType, array);
			ILGenerator iLGenerator = methodBuilder.GetILGenerator();
			for (int num = 0; num < array.Length; num++)
			{
				iLGenerator.Emit(OpCodes.Ldarg, num + 1);
			}
			iLGenerator.Emit(OpCodes.Call, method);
			iLGenerator.Emit(OpCodes.Ret);
			typeBuilder.DefineMethodOverride(methodBuilder, item);
		}
		return Activator.CreateInstance(typeBuilder.CreateType());
	}
}
