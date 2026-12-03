# ADR-0054: 扩展块的 `public`、块之间不能重名、不能和被扩展类型的成员同名、什么类型都能扩展

- 状态：已接受
- 日期：2026-12-01

## 背景

第四十六轮讨论。M2 开始让 Nyxel 自己声明扩展。写法（ADR-0014 决策 3）、泛型扩展（ADR-0031 决策 4）、`var self` 扩展（ADR-0032 决策 2）、调用扩展的规则（ADR-0051）都已经定了；实现时还缺四条：`public` 的扩展成员别的程序集能不能用、几个块里的同名成员、和被扩展类型自己的成员同名、能扩展哪些类型。

扩展是从外面给一个类型加方法和属性：`pos.Flat()` 其实是调用静态函数 `Vector3Extensions.Flat(pos)`，点前面的值（接收者）是第一个实参。C# 那边，同一个命名空间里扩展 `Vector3` 的块都放进一个静态类 `Vector3Extensions`（ADR-0014）。

用 Roslyn 5.9（C# 14）确认了 extension 块的行为：

- 同一个类里两个块给同一个类型加同名的函数是 CS0111；函数和属性同名是 CS0102；实例成员和静态成员同名、`extension(ref S)` 和 `extension(S)` 里的同名函数也是 CS0111。私有成员一样算。
- 给不同的类型加同名的实例成员可以（`List<int>`、`List<float>`、`List<T>` 各一个 `Total`），调用时选更具体的那个；但同名、参数相同的静态成员仍是 CS0111（`List<int>` 和 `List<float>` 各一个 `Empty()`），泛型块和带约束的泛型块里的同名函数也是（约束不算签名）。`string` 和 `string?` 的块里的同名函数是 CS0111。
- 扩展成员和被扩展类型自己的成员同名，不报错也不警告：`List<int>` 的扩展 `Add(a, b)` 在 `list.Add(1, 2)` 时被调用，`list.Add(1)` 调 List 自己的；扩展属性 `Count` 永远用不上。
- `public static class` 里扩展 `internal` 类型的 `public` 成员是 CS0051；类是 `internal` 时可以。
- 类型参数、`string?`、`int?`、数组、元组、委托都能扩展。`int?` 的扩展不能在 `int` 的值上调用（CS1929）。
- 按值接收 struct 的扩展属性写 setter 照样编过，改的是副本（`s.P = 3` 之后 `s.X` 仍是 0）；按 `ref` 接收时，临时值、属性、只读字段上读这个属性都编不过（CS1510、CS0206、CS0192）。
- 和 extension 块所在的类同名的类型是 CS0101；extension 块只能写在顶层、非泛型的静态类里（CS9283）。

四项都按推荐定。

## 决策

1. **扩展块和类一样有两层可见性：块默认只在本程序集可见，给别的程序集用写 `public extension`。**（补充 ADR-0014 决策 3）

   ```nyxel
   public extension Vector3 {
       public func Flat(self) -> Vector3 = new Vector3(self.X, 0, self.Z)   // 别的程序集 import 后能用
   }

   extension Vector3 {
       public func Up(self) -> Vector3 = ...      // 只在本程序集
       func Helper(self) -> float = ...           // 只在这个块里
   }
   ```

   - 块里成员的可见性不变：默认私有（只在这个块里可见），`public` 在块看得见的地方都能用。`protected` 是编译错误：扩展没有子类。
   - 块上只能写 `public`。
   - `public extension` 扩展的类型也要是 `public` 的（C# 的 CS0051），同“公开类型的基类型也是 `public`”（ADR-0052）。类型实参也算：`public extension List<Slime>` 要 `Slime` 是 `public`。
   - 道理：ADR-0014 说“可见性同类成员”。类是两层：类型默认只在本程序集可见，成员的 `public` 只在类型看得见的地方有效。扩展块照这个规矩，读者不用另记一套；否则同一个 `public` 写在类里只在本程序集，写在扩展里却对所有程序集公开。
   - C# 那边：类有一个 `public extension` 的块就是 `public`，否则 `internal`；`public extension` 里的 `public` 成员是 `public`，别的块里的 `public` 成员是 `internal`，私有的是 `private`。

2. **同一个命名空间里，扩展同一个类型的所有块合起来像一个类型的成员：名字不能重复。**（补充 ADR-0011 决策 5）

   ```nyxel
   // A.nyxel
   extension Vector3 { func Helper(self) -> float = ... }
   // B.nyxel，同一个命名空间
   extension Vector3 { func Helper(self) -> float = ... }          // 错误：A.nyxel 第 2 行已经有 Helper

   extension<T> List<T> { public func Total(self) -> int = ... }
   extension List<int> { public func Total(self) -> int = ... }    // 错误：同上
   ```

   - 函数、属性之间都算，静态的和实例的、私有的和 `public` 的、`self` 和 `var self` 的也都算。
   - “同一个类型”只看类型本身，不看类型实参：`List<int>`、`List<float>`、`List<T>` 都是 List。`T?` 和 `T` 算一个。所有数组（同一种 `array` / `array2d` / `array3d`）算一个，所有元组算一个，所有函数类型 `func(...)` 算一个，所有类型参数（`extension<T> T`）算一个。两个命名空间里同名的类型（`System.Numerics.Vector3` 和 `Engine.Vector3`）也算一个：C# 那边是同一个类。
   - 不同命名空间里的块不受影响，调用时按层找（ADR-0051）。
   - 道理：Nyxel 自己的函数不能重载（ADR-0011）。照 C#，`List<int>` 和 `List<T>` 可以各有一个 `Total`，`ints.Total()` 选更具体的那个，这就是一种重载，读者要比较两个块才知道调的是谁。这样定也正好不会在 C# 那边撞名。代价：两个文件里的私有 `Helper` 也不能重名，诊断指出另一个在哪。

3. **扩展成员不能和被扩展类型看得见的成员同名。**（同 ADR-0052 决策 3）

   ```nyxel
   extension List<int> {
       public func Add(self, a: int, b: int) { ... }   // 错误：List<int> 已经有 Add
       public property Count: int { get = 99 }         // 错误：List<int> 已经有 Count
   }
   ```

   - 看得见的成员：`public` 的（.NET 类型的 `internal`、`protected` 和 Nyxel 类型的私有、`protected` 成员不算，扩展里本来就用不了），包括从基类、接口、`object` 继承来的；函数、字段、属性、事件、enum 的 case 都算，静态的和实例的也算。
   - 被扩展的是类型参数时，看它的约束（基类、接口）和 `object` 的成员。值类型的 `T?` 还看 `Nullable<T>` 的成员（`Value`、`HasValue`）：ADR-0051 下 `T?` 的值有这些名字时不找扩展。
   - 道理：同名的扩展成员要么永远调不到（属性 `Count`），要么等于给别人的类型加了一个重载（`Add(a, b)`），两种都会让读者看错调的是谁。库或引擎升级后类型新加了同名的成员，重新编译会报出来，不会悄悄换成调新成员。

4. **什么类型都能扩展，同 C#。**

   ```nyxel
   extension string? {                        // 接收者可以是 null
       public func OrEmpty(self) -> string = self ?? ""
   }
   let name: string? = self.FindName()
   let text = name.OrEmpty()                  // 不用先检查（ADR-0051 决策 1）

   extension array<int> { ... }
   extension func(Enemy) -> bool { ... }
   extension<T: IComparable<T>> T { ... }     // ADR-0031 决策 4
   extension Spawner { ... }                  // 自己声明的类型
   extension IDamageable { ... }              // 自己声明的接口：接口里还不能写带体的函数（ADR-0052 决策 4）
   ```

   - `self` 的类型就是 `extension` 后面写的类型。扩展 `T?` 时 `self` 是 `T?`，用之前要检查。`int?` 的扩展不能在 `int` 的值上调用（ADR-0051 决策 3：接收者不做这种转换）。
   - 扩展自己声明的类型时，同样只能用它的 `public` 成员（ADR-0014）。
   - language-reference 里“给不是自己定义的类型加方法和属性”说的是用途，不是规则。

## 备选方案

- 跨程序集：**成员写 `public` 就对所有程序集公开**（ADR-0014 原文的字面意思）：少写一个词，但 `public` 在类里和扩展里含义不同；脚本程序集会在没打算的时候把扩展暴露给引用它的程序集。
- 块之间同名：**同 C#，只有类型实参也相同的才冲突**：`List<int>` 和 `List<T>` 可以各有一个 `Total`，调用时选更具体的。不选：等于允许重载（ADR-0011）；私有成员同名时 C# 那边仍然冲突，编译器还得给私有成员改名。
- 和被扩展类型的成员同名：**同 C#，允许**，自己的成员优先、不适用时才找扩展（ADR-0051 决策 2 对 .NET 的扩展仍是这样）。不选：同名的扩展要么调不到，要么成了重载，见决策 3。
- 能扩展的类型：**自己声明的 class、struct、enum 不能扩展**，成员直接写进类型里：一个类型的成员不会分在两处，但多一条例外；给自己的接口写扩展又是常见需要。

## 后果

- 补充 ADR-0011 决策 5（扩展块之间的名字）、ADR-0014 决策 3（块上的 `public`、扩展什么类型）。ADR-0051 决策 2 的“自己的成员优先”仍然适用于 .NET 的扩展：Nyxel 声明的扩展不会和类型自己的成员同名。
- 修改了 ADR-0014 决策 3 的翻译：`static partial class` 改成 `static class`。一个命名空间里扩展同一个类型的块由编译器写进一个类，`partial` 没有作用（别的程序集也加不进这个类）。原文已改，见它的修订记录。
- 实现时定的工程细节（semantic-analysis.md、lowering.md）：
  - C# 那边的类名按 Nyxel 的写法：`Vector3Extensions`、`ListExtensions`、`IntExtensions`、`StringExtensions`、`ArrayExtensions`、`Array2dExtensions`、`FuncExtensions`；类型参数的是 `GenericExtensions`；`T?` 同 `T`（元组类型还不支持，到时是 `TupleExtensions`）。决策 2 的“同一个类型”就是同一个类。和这个类同名的 Nyxel 类型是编译错误（NYX2149），Nyxel enum 放函数的类（ADR-0029）也一样；扩展 Nyxel enum 的块写进 enum 的那个类，所以也不能和 enum 的私有函数同名。
  - `public extension` 里的 `public` 成员是 C# 的 `public`，别的块里的是 `internal`，私有的是 `private`；类有一个 `public extension` 就是 `public`。
  - 扩展 `T?` 时，`self == null` 这类检查像对参数一样收窄 `self`。
  - 名字后面写的类型实参只是函数自己的，块的由接收者推出（`list.Map<string>(f)`），同 C# 14。
  - struct 的扩展属性带 `set` 先不支持（NYX2001）：按值接收时 C# 的 setter 改的是副本，按 `ref` 接收又让临时值上读不了这个属性，降级要另想办法。
  - 扩展里的运算符随运算符一步做。
- 语言参考“扩展”一节按本 ADR 更新。
