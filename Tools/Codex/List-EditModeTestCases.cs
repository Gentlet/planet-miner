using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

// test run은 Explicit인 fixture의 하위 케이스도 제외한다. test list가 제공하는 개별 케이스의
// RunState만으로는 fixture에서 상속한 제외 조건을 알 수 없어 같은 EditMode 테스트 트리를 읽는다.
void Collect(ITestAdaptor test, List<string> names)
{
    if (test.RunState == RunState.Explicit ||
        test.Method?.MethodInfo?.GetCustomAttributes(true).Any(a => a.GetType().Name == "ExplicitAttribute") == true ||
        test.TypeInfo?.Type?.GetCustomAttributes(true).Any(a => a.GetType().Name == "ExplicitAttribute") == true)
    {
        return;
    }
    if (!test.IsSuite && !test.HasChildren)
    {
        names.Add(test.FullName);
        return;
    }
    if (test.HasChildren)
    {
        foreach (var child in test.Children)
        {
            Collect(child, names);
        }
    }
}

var runner = ScriptableObject.CreateInstance<TestRunnerApi>();
try
{
    var discovered = new TaskCompletionSource<ITestAdaptor>();
    runner.RetrieveTestList(TestMode.EditMode, root => discovered.SetResult(root));
    var names = new List<string>();
    Collect(await discovered.Task, names);
    return new { testNames = names.ToArray() };
}
finally
{
    UnityEngine.Object.DestroyImmediate(runner);
}
