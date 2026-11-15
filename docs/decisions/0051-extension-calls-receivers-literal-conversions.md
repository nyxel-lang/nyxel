# ADR-0051: 调用扩展：`T?` 的接收者、自己的成员和扩展谁先、接收者的转换、字面量第 1 步的引用转换

- 状态：已接受
- 日期：2026-11-15

## 背景

第四十三轮讨论。M2 实现调用 .NET 的扩展方法（`list.Where(...)`）时碰到的四个问题。

扩展方法是第一个参数带 `this` 的静态方法：`list.Where(f)` 就是 `Enumerable.Where(list, f)`。点前面的值叫接收者，它变成第一个实参。C# 14 的 extension 块（ADR-0014 的扩展降级成的就是它）也一样，还多了扩展属性和静态扩展成员。ADR-0014 定了 Nyxel 自己写扩展的写法，调用这边只写了“使用方 `import` 扩展所在的命名空间后可见，类型本身的成员优先于扩展”。实现时还缺四条：

- ADR-0041 定了 `T?` 没有成员。可有的扩展第一个参数就写着 `T?`，本来就是给可能为 null 的值用的：.NET 的 `MemoryExtensions.AsSpan(this string? text)`，常见的自写工具 `IsNullOrEmpty(this string? s)`。
- “类型本身的成员优先”没说自己的成员有、却用不上的时候怎么办：`list.Contains(3, comparer)` 里 `List` 自己的 `Contains` 只收一个实参。
- C# 里接收者转换成第一个参数时，只经过同一类型、引用转换、装箱。Nyxel 的字面量会跟着参数类型变（ADR-0037），点前面是字面量时跟不跟着变，没写。
- ADR-0037 第 1 步要求有类型的实参“原样传进去”，参数类型和实参类型完全相同。LINQ 的接收者几乎都要从 `List<T>`、`array<T>` 转成 `IEnumerable<T>`，于是 `weights.Contains(0.5)` 第 1 步不适用，第 2 步按 C# 又推不出 `T`（NYX2111）。静态写法 `Enumerable.Contains(weights, 0.5)` 现在已经是这样，`Array.IndexOf(weights, 0.5)` 却能编过。

用 Roslyn 5.9 确认了 C# 的行为（`maybe` 是 `string?`）：`maybe.AsSpan()` 没有警告；第一个参数是 `string` 的扩展给 `maybe` 用只警告 CS8604；`list.Contains(3, comparer)` 选 `Enumerable.Contains`；`list.Count()` 跳过不能调用的属性 `Count`，选 `Enumerable.Count()`；`long` 的值调用第一个参数是 `int` 的扩展报 CS1929。

四项都按推荐定。第 4 项第一次没讲清楚，补充了“原样”为什么这么严（怕 `int` 实参转 `float` / `double` 时选哪个重载说不清）、引用转换是什么之后定的。

## 决策

1. **`T?` 的值能调用第一个参数接受 null 的扩展**（补充 ADR-0041 决策 3）：

   ```nyxel
   let name: string? = self.FindName()
   let span = name.AsSpan()        // AsSpan(this text: string?)：null 时得到空的 span
   let n = name.Count()            // 错误 NYX2057：Count 的 source 不能是 null，先检查
   if name != null {
       let m = name.Count()        // 可以
   }
   ```

   - 第一个参数是 `T?` 的扩展，以及没有可空标注的程序集里的扩展（参数按 ADR-0009 读成 `T?`），`T?` 的值可以直接调用。第一个参数不接受 null 的，报 NYX2057，同 `T?` 的成员。
   - “`T?` 没有成员”说的是类型自己的成员，不变：`T` 自己有这个名字的成员时照旧报 NYX2057，不去找扩展。
   - 同一个名字既有接受 `T?` 的扩展、又有不接受的，`T?` 的值用前一种。

2. **类型自己的成员和扩展谁先，同 C#**（补充 ADR-0014 决策 3）：

   ```nyxel
   import System.Linq

   list.Contains(3)              // List 自己的 Contains(item: int)
   list.Contains(3, comparer)    // List 的 Contains 只收一个实参 → Enumerable.Contains
   list.Count                    // List 自己的属性
   list.Count()                  // 属性 Count 不能调用 → Enumerable.Count()
   ```

   - 调用时（`x.Name(...)`）先找类型自己能调用的成员：函数，或者函数类型的字段、属性。其中有适用的就用它；没有（同名的函数和实参都对不上，或者同名的只是普通的字段、属性）才找扩展。
   - 不调用时（`x.Name`），类型自己有这个名字的成员就用它，没有才找扩展属性。
   - 扩展按层找，顺序同 ADR-0033 查类型：文件所在的命名空间，往外一层层到全局命名空间，最后是 `import` 的命名空间，几个 `import` 算同一层。哪一层先有适用的就用那一层，后面的层不看；同一层里按重载决议选，谁也不比谁好时报二义（NYX2014）。
   - 用 `under` 起了别名的命名空间（ADR-0033）不算导入，它里面的扩展看不见，同它里面的类型要经过别名，同 C# 的 `using L = System.Linq;`。

3. **接收者转换成扩展的第一个参数时，只经过同一类型、引用转换、装箱，同 C#**：

   ```nyxel
   // C# 里声明的：Twice(this int x)、Halve(this float x)
   5.Twice()                 // 可以：5 是 int
   let n: long = 5
   n.Twice()                 // 错误：long 不会变成 int
   2.Halve()                 // 错误：2 是 int
   (2 as float).Halve()      // 要这样写
   ```

   - 不做数值转换，`int` 也不会包装成 `int?`。
   - 点前面的字面量用默认类型（整数是 `int`，小数是 `double`，ADR-0007），不跟着第一个参数变：点前面的值先要有类型，才知道去找谁的成员。ADR-0037 的“字面量跟着”只管实参之间。

4. **字面量跟着有类型的实参时（ADR-0037 第 1 步），有类型的实参可以经过引用转换和装箱，不能经过数值转换**（修订 ADR-0037 决策 1）：

   ```nyxel
   let weights = new array<float>(3)
   weights.Contains(0.5)                // Contains<float>：0.5 是 float
   Enumerable.Contains(weights, 0.5)    // 同上
   self.Hit(slime, 0.5)                 // Hit(e: Enemy, x: float)：Slime 当 Enemy 看，0.5 是 float
   Math.Max(count, 0.5)                 // count 是 int：照旧，int 转 float 是数值转换，第 1 步不管，按 C# 是 double
   ```

   - 引用转换：值不变，换一个类型去看它。子类到父类和接口、协变逆变（ADR-0031）、`array<T>` 到 `IEnumerable<T>`。装箱：值类型当 `object` 或接口看。这两种都不改变数值的类型，字面量的类型仍然只来自实参自己的数值类型，ADR-0037 要排除的情况（`int` 实参转 `float` 还是 `double`）照旧排除。
   - 接收者在第 1 步里也是这样，它本来就只能经过这两种（决策 3）。
   - 几个重载都适用时，照旧按 C# 的“更好的转换”比较：原样传进去的比经过转换的好。

C# 那边的几种写法照已有的 ADR 处理：

- C# 的 `this ref S` 扩展当作 `var self` 函数（ADR-0032）：接收者要能改，在副本上调用报 NYX2080，只读的报 NYX2081。`this in S` 当作 `self`。
- 给 struct 的扩展属性赋值算“改”，同 struct 自己的属性（ADR-0044）。
- 静态写法 `Enumerable.Where(list, f)` 照旧能写。C# 14 extension 块里属性的访问器编成 `get_X(接收者)` 这样的静态函数，Nyxel 里不能按名字调用，同普通属性的访问器。
- 静态扩展成员（C# 的 `extension(Vector3)` 里的 `static` 成员）写 `Vector3.FromAngle(...)`，同 ADR-0014。

## 备选方案

- 决策 1：
  - **`T?` 的值一律不能调扩展**：“`T?` 没有成员”不留例外，`name.AsSpan()` 要先检查，或者写成 `MemoryExtensions.AsSpan(name)`。规则最简单，但 `this string?` 的扩展本来就是为 null 准备的，绕一下没有好处。
  - **同 C#，都能调**：第一个参数不接受 null 时 C# 只警告。ADR-0009 里 C# 只警告的空值问题，Nyxel 都报错。
- 决策 2：
  - **类型自己有同名的成员就不找扩展**：读者不用想“自己的不适用时会落到哪”，但 `list.Contains(3, comparer)`、`list.Count()` 这些 C# 的常见写法都要改成静态调用，Agent 照 C# 写会出错。
  - **所有看得见的扩展放在一起选，不分层**：少一条规则，但和 ADR-0033 查类型的顺序不一致；项目自己命名空间里的扩展和导入的同名时，会变成二义。
- 决策 3：**点前面的字面量跟着第一个参数变**（ADR-0037 的延伸）：`2.Halve()` 能写，但同一个 `2` 在 `2.ToString()` 里是 `int`，它的类型要看后面调的是什么。
- 决策 4：
  - **只放宽接收者**：改动最小，但 `weights.Contains(0.5)` 能编过、`Enumerable.Contains(weights, 0.5)` 不能，同一个调用换一种写法结果就不同。
  - **不改，写 `0.5 as float`**：同 C#（C# 要写 `0.5f`），但 LINQ 里带小数字面量的调用都要写 `as float`。

## 后果

- 改了已合进 main 的 ADR-0037：决策 1 的“原样传进去”改成“不经过数值转换，可以经过引用转换和装箱”，原来的规则挪进它的备选方案。
- 补充 ADR-0014 决策 3（调用扩展）、ADR-0041 决策 3（`T?` 的扩展），没有改动原来的规则。
- language-reference“扩展”加“调用扩展”一节，“调用里的字面量”改写第 1 步；semantic-analysis.md 写进实现，lowering.md 写进降级（扩展调用写成它本来的静态调用，C# 不用再找一遍）。
- 新的错误码：NYX2114（扩展不是给这个类型的，要 `as` 才转得过去时给出写法）、NYX2115（扩展在没导入的命名空间里，给出该加的 `import`）、NYX2116（扩展不接受这些实参）。`T?` 的值调了不接受 null 的扩展，照旧是 NYX2057。
- C# 14 还让数组在点前面转成 `Span<T>`（first-class span），`weights.Contains(0.5)` 在 C# 14 里选 `MemoryExtensions.Contains`。这种转换 Nyxel 还没有（随 C# 定义的隐式转换一起做），选的是 `Enumerable.Contains`，同 C# 13，结果一样。做那一步时再看要不要跟。
- 实现时修了一处已有的问题：`e?.Weakness()`（Nyxel enum 的函数，降级成 extension 块的静态方法）生成的 C# 编不过。扩展调用碰到同样的情况，现在 `?.` 后面接的是把接收者当实参的调用时，降级成先测再取（lowering.md“`?.`”）。
