using ChilliSource.Cloud.Core.LinqMapper;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Text;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace ChilliSource.Cloud.Core.Tests
{    
    public class MaterializerTests: IDisposable
    {
        private readonly StringBuilder Console = new StringBuilder();
        private readonly ITestOutputHelper _output;

        public void Dispose()
        {
            var outputStr = Console.ToString();
            if (outputStr.Length > 0)
            {
                _output.WriteLine(outputStr);
            }
        }

        public MaterializerTests(ITestOutputHelper output)
        {
            _output = output;

            LinqMapper.LinqMapper.Reset();
            LinqMapper.Materializer.Reset();

            LinqMapper.Materializer.TreeTraversal = LinqMapper.TreeTraversal.ChildrenFirst;
        }

        [Fact]
        public void TestTracker()
        {
            using (var tracker = new MaterializerTracker())
            {
                var object1 = new ProjectionClassA() { Name = "name1" };

                Assert.True(tracker.BeginTrackObject(object1));
                object1.Name = "other name 2";

                Assert.False(tracker.BeginTrackObject(object1));
            }
        }

        [Fact]
        public void SimpleTest()
        {
            LinqMapper.LinqMapper.CreateMap<ClassA, ProjectionClassA>();

            LinqMapper.Materializer.RegisterAfterMap<ProjectionClassA>((o) =>
            {
                o.Name = o.Name + "_afterMap";
            });

            ClassA[] objects = new ClassA[] { new ClassA() { Name = "my name" } };

            var result = objects.AsQueryable().Materialize<ClassA, ProjectionClassA>().FirstOrDefault();

            Assert.Equal(result.Name, "my name_afterMap");
        }

        [Fact]
        public void TestWithContext()
        {
            LinqMapper.LinqMapper.CreateMap<ClassA, ProjectionClassA>()
                .CreateRuntimeMap<ContextA>((ctx) => runtimeMapA(ctx));

            LinqMapper.Materializer.RegisterAfterMap<ProjectionClassA, ContextA>((o, ctx) =>
            {
                o.Name = o.Name + ctx.MaterializeValue;
            });

            ClassA[] objects = new ClassA[] { new ClassA() { Name = "my name" } };

            var result = objects.AsQueryable().Materialize<ClassA, ProjectionClassA>()
                            .Context(new ContextA() { LinqMapperValue = "B", MaterializeValue = "A" })
                            .ToList();

            Assert.Equal(result[0].Name, "my nameBA");
        }

        [Fact]
        public void TestHierarchyAfterMap()
        {
            LinqMapper.LinqMapper.CreateMap<ClassA, ProjectionClassA>();

            LinqMapper.Materializer.RegisterAfterMap<BaseClassA>((o) =>
            {
                o.Name = o.Name + "_base";
            });

            LinqMapper.Materializer.RegisterAfterMap<IClassA>((o) =>
            {
                o.Name = o.Name + "_interface";
            });

            LinqMapper.Materializer.RegisterAfterMap<ProjectionClassA>((o) =>
            {
                o.Name = o.Name + "_concrete";
            });

            ClassA[] objects = new ClassA[] { new ClassA() { Name = "my name" } };

            var result = objects.AsQueryable().Materialize<ClassA, ProjectionClassA>().FirstOrDefault();

            Assert.Equal(result.Name, "my name_interface_base_concrete");
        }

        [Fact]
        public void TestDictionary()
        {
            LinqMapper.LinqMapper.CreateMap<ClassA, ProjectionClassA>();

            LinqMapper.Materializer.RegisterAfterMap<KeyA>((o) =>
            {
                o.KeyName = o.KeyName + "_keyAfterMap";
            });

            LinqMapper.Materializer.RegisterAfterMap<ProjectionClassA>((o) =>
            {
                o.Name = o.Name + "_afterMap";
            });

            ClassA[] objects = new ClassA[] { new ClassA() { Name = "OriginalValue" } };

            Stopwatch watch = Stopwatch.StartNew();
            var result = objects.AsQueryable().Materialize<ClassA, ProjectionClassA>()
                            .To(q => q.ToDictionary(a => new KeyA() { KeyName = "Key" + a.Name }));
            watch.Stop();

            Stopwatch watch2 = Stopwatch.StartNew();
            var result2 = objects.AsQueryable().Materialize<ClassA, ProjectionClassA>()
                            .To(q => q.ToDictionary(a => new KeyA() { KeyName = "Key" + a.Name }));
            watch2.Stop();

            Console.AppendLine("First run (ms): " + watch.Elapsed.TotalMilliseconds);
            Console.AppendLine("Second run (ms): " + watch2.Elapsed.TotalMilliseconds);

            Assert.Equal(result.First().Key.KeyName, "KeyOriginalValue_keyAfterMap");
            Assert.Equal(result.First().Value.Name, "OriginalValue_afterMap");
        }

        [Fact]
        public void TestRecursion()
        {
            LinqMapper.Materializer.RegisterAfterMap<RecursiveNodeB>((b) =>
            {
                b.Text = b.Text + "_afterB";
            });

            var nodeA = new RecursiveNodeA() { Text = "node A", ChildrenA = new RecursiveNodeA[] { new RecursiveNodeA() { Text = "node A.1" } } };
            var nodeB = new RecursiveNodeB { Text = "node B", ChildrenA = new RecursiveNodeA[] { new RecursiveNodeA() { Text = "node BA.1" } } };

            nodeA.ChildrenB = new RecursiveNodeB[] { nodeB };

            LinqMapper.Materializer.ApplyAfterMap(nodeA, null);
        }

        [Fact]
        public void TestRecursion2()
        {
            var nodeA = new RecursiveNodeA() { Text = "node A", ChildrenA = new RecursiveNodeA[] { new RecursiveNodeA() { Text = "node A.1" } } };
            var nodeB = new RecursiveNodeB { Text = "node B", ChildrenA = new RecursiveNodeA[] { new RecursiveNodeA() { Text = "node BA.1" } } };

            nodeA.ChildrenB = new RecursiveNodeB[] { nodeB };

            LinqMapper.Materializer.ApplyAfterMap(nodeA, null);
            LinqMapper.Materializer.ApplyAfterMap(nodeA, null);
        }

        [Fact]
        public void TestRecursion3()
        {
            LinqMapper.Materializer.RegisterAfterMap<RecursiveNodeA>((a) =>
            {
                a.Text = a.Text + "_afterA";
            });

            LinqMapper.Materializer.RegisterAfterMap<RecursiveNodeB>((b) =>
            {
                b.Text = b.Text + "_afterB";
            });

            var nodeA = new RecursiveNodeA() { Text = "node A", ChildrenA = new RecursiveNodeA[] { new RecursiveNodeA() { Text = "node A.1" } } };
            //nodeB recursive 
            var nodeB = new RecursiveNodeB { Text = "node B", ChildrenA = new RecursiveNodeA[] { new RecursiveNodeA() { Text = "node BA.1" }, nodeA } };

            nodeA.ChildrenB = new RecursiveNodeB[] { nodeB };

            LinqMapper.Materializer.ApplyAfterMap(nodeA, null);
        }

        [Fact]
        public void TestCollectionAfterMapUsesDefaultTraversal()
        {
            var order = new List<string>();

            LinqMapper.Materializer.RegisterAfterMap<IEnumerable<ChildProjection>>((children) =>
            {
                order.Add("collection");
            });

            LinqMapper.Materializer.RegisterAfterMap<ChildProjection>((child) =>
            {
                order.Add("child:" + child.Name);
            });

            var parent = CreateParentProjection();

            LinqMapper.Materializer.ApplyAfterMap(parent, null);

            //ChildrenFirst (the default): items are visited one at a time before the collection action.
            Assert.Equal(new string[] { "child:a", "child:b", "collection" }, order.ToArray());
        }

        [Fact]
        public void TestCollectionAfterMapRootFirstOverride()
        {
            var order = new List<string>();

            LinqMapper.Materializer.RegisterAfterMap<IEnumerable<ChildProjection>>((children) =>
            {
                order.Add("collection");
                foreach (var child in children)
                {
                    child.Name = child.Name + "_batch";
                }
            }, LinqMapper.TreeTraversal.RootFirst);

            LinqMapper.Materializer.RegisterAfterMap<ChildProjection>((child) =>
            {
                order.Add("child:" + child.Name);
            });

            var parent = CreateParentProjection();

            LinqMapper.Materializer.ApplyAfterMap(parent, null);

            //The collection action runs first, so the item action sees the batched values.
            Assert.Equal(new string[] { "collection", "child:a_batch", "child:b_batch" }, order.ToArray());

            //The global default is left alone.
            Assert.Equal(LinqMapper.TreeTraversal.ChildrenFirst, LinqMapper.Materializer.TreeTraversal);
        }

        [Fact]
        public void TestAfterMapTraversalOverrideDoesNotPropagate()
        {
            var order = new List<string>();

            LinqMapper.Materializer.RegisterAfterMap<IEnumerable<ChildProjection>>((children) =>
            {
                order.Add("collection");
            }, LinqMapper.TreeTraversal.RootFirst);

            LinqMapper.Materializer.RegisterAfterMap<ChildProjection>((child) =>
            {
                order.Add("child:" + child.Name);
            });

            LinqMapper.Materializer.RegisterAfterMap<GrandChildProjection>((detail) =>
            {
                order.Add("detail:" + detail.Name);
            });

            var parent = CreateParentProjection();

            LinqMapper.Materializer.ApplyAfterMap(parent, null);

            //Only the collection node is RootFirst. Its descendants keep using the default (ChildrenFirst),
            //i.e. each detail is still visited before its own child.
            Assert.Equal(new string[] { "collection", "detail:a.detail", "child:a", "detail:b.detail", "child:b" }, order.ToArray());
        }

        [Fact]
        public void TestAfterMapTraversalOverrideWithContext()
        {
            var order = new List<string>();

            LinqMapper.Materializer.RegisterAfterMap<IEnumerable<ChildProjection>, ContextA>((children, ctx) =>
            {
                order.Add("collection" + ctx.MaterializeValue);
            }, LinqMapper.TreeTraversal.RootFirst);

            LinqMapper.Materializer.RegisterAfterMap<ChildProjection>((child) =>
            {
                order.Add("child:" + child.Name);
            });

            var parent = CreateParentProjection();

            var context = LinqMapper.LinqMapper.CreateContext();
            context.SetContext<ContextA>(new ContextA() { MaterializeValue = "A" });

            LinqMapper.Materializer.ApplyAfterMap(parent, context);

            Assert.Equal(new string[] { "collectionA", "child:a", "child:b" }, order.ToArray());
        }

        [Fact]
        public void TestGlobalRootFirstTraversal()
        {
            var order = new List<string>();

            LinqMapper.Materializer.TreeTraversal = LinqMapper.TreeTraversal.RootFirst;

            LinqMapper.Materializer.RegisterAfterMap<ChildProjection>((child) =>
            {
                order.Add("child:" + child.Name);
            });

            LinqMapper.Materializer.RegisterAfterMap<GrandChildProjection>((detail) =>
            {
                order.Add("detail:" + detail.Name);
            });

            var parent = CreateParentProjection();

            LinqMapper.Materializer.ApplyAfterMap(parent, null);

            Assert.Equal(new string[] { "child:a", "detail:a.detail", "child:b", "detail:b.detail" }, order.ToArray());
        }

        private static ParentProjection CreateParentProjection()
        {
            return new ParentProjection()
            {
                Children = new List<ChildProjection>()
                {
                    new ChildProjection() { Name = "a", Detail = new GrandChildProjection() { Name = "a.detail" } },
                    new ChildProjection() { Name = "b", Detail = new GrandChildProjection() { Name = "b.detail" } }
                }
            };
        }

        private Expression<Func<ClassA, ProjectionClassA>> runtimeMapA(ContextA ctx)
        {
            return (ClassA a) => new ProjectionClassA() { Name = a.Name + ctx.LinqMapperValue };
        }

        public class KeyA
        {
            public string KeyName { get; set; }

            public override bool Equals(object obj)
            {
                var cast = obj as KeyA;
                if (obj == null)
                    return false;

                return this.KeyName == cast.KeyName;
            }

            public override int GetHashCode()
            {
                return KeyName?.GetHashCode() ?? 0;
            }
        }

        public class ContextA
        {
            public string LinqMapperValue { get; set; }
            public string MaterializeValue { get; set; }
        }

        public class ClassA
        {
            public int Id { get; set; }
            public string Name { get; set; }
        }

        public interface IClassA
        {
            string Name { get; set; }
        }

        public class BaseClassA
        {
            public string Name { get; set; }
        }

        public class ProjectionClassA : BaseClassA, IClassA
        {
        }

        public class RecursiveNodeA
        {
            public string Text { get; set; }
            public RecursiveNodeA[] ChildrenA { get; set; }
            public RecursiveNodeB[] ChildrenB { get; set; }
        }

        public class RecursiveNodeB
        {
            public string Text { get; set; }
            public RecursiveNodeA[] ChildrenA { get; set; }
        }

        public class ParentProjection
        {
            public List<ChildProjection> Children { get; set; }
        }

        public class ChildProjection
        {
            public string Name { get; set; }
            public GrandChildProjection Detail { get; set; }
        }

        public class GrandChildProjection
        {
            public string Name { get; set; }
        }
    }
}
