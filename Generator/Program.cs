using Domain.Entities;
using Generator;
using Newtonsoft.Json.Linq;
using System.Reflection;

public class TT
{
    public string operationId { get; set; }
}

internal class Program
{
    private static void Main(string[] args)
     {
        //string[] entities = { };
        var tool = new GeneratorTool(nameof(ReportCategory));
       
        tool.GeneratorDefaultClasses(false);

        //کامنت نشود
        //var tool = new GeneratorTool([nameof(MozdPayeSanavatGraideShaghel)]);


        // تکمیل فرانت
        string JsonPath = Path.Combine(Path.GetDirectoryName(Assembly.GetEntryAssembly().Location),
            "../../../../web/wwwroot/api/specification.json");

        //اسم نرم افزار
        string appName = "Report";
        string projectFolder = "HogoghVaDastmozd";
        string Json = File.ReadAllText(JsonPath);
        JObject j = JObject.Parse(Json);
        var paths = j["paths"].ToList().Select(x => x.First).Select(x => x.First).Select(x => x.First["operationId"]?.ToString()).Where(x => x.Contains("Pagination")).ToList();
        var entities = paths.Where(x => x == $"Get{nameof(ReportCategory)}WithPagination")!;


        string frontPath = Path.Combine(Path.GetDirectoryName(Assembly.GetEntryAssembly().Location),
           $"../../../../../ReportGenratorFrontend/src/app/Projects/{projectFolder}");
        //نام پوشه ای که قرار است کامپوننت در آن ایجاد شود
        string folder = "EtelaatePaye";

        //کامنت نشود
        GenerateGridImport(frontPath);
        string componentPath = string.IsNullOrEmpty(folder) ? frontPath : frontPath + "/" + folder;
        foreach (var path in entities)
        {

            if (path == "GetCharkheshShiftehWithPagination") continue;

    //        string component = path.Replace("Get", "").Replace("WithPagination", "").Replace("Pagination", "");
    //        AngularTableGenerator angularTableGenerator = new AngularTableGenerator(
    //            "C:\\Users\\h.sabbagh\\Desktop\\New folder",
    //              path,
    //              component);
    //        angularTableGenerator.CreateComponent();
    //        AngularComponentGenerator angularComponentGenerator = new AngularComponentGenerator(
    //            $"C:\\Users\\h.sabbagh\\Desktop\\New folder\\{component}",
    //             $"Create{component}",
    //             $"Create{component}");
    //        angularComponentGenerator.CreateComponent();
            string component = path.Replace("Get", "").Replace("WithPagination", "").Replace("Pagination", "");
            AngularTableGenerator angularTableGenerator = new AngularTableGenerator(
                $"{componentPath}",
                  path,
                  component);
            angularTableGenerator.CreateComponent(appName);
            AngularComponentGenerator angularComponentGenerator = new AngularComponentGenerator(tool._entityTypes,
                $"{componentPath}\\{component}",
                 $"Create{component}",
                 $"Create{component}", folder);
            angularComponentGenerator.CreateComponent(appName);
            //کامنت نشود
            GenerateRoute(component, $"{componentPath}\\{component}");
        }

    }
    /// <summary>
    /// به این متود دست نزنید.حتی شما دوست عزیز
    /// </summary>
    /// <param name="path"></param>
    private static void GenerateGridImport(string path)
    {
        path = Path.Combine(path, "../../Shared/Services");
        string _value = $@"export {{BaseComponent,TableConfig}} from '../Base/base.component';";
        if (!File.Exists($"{path}/gridComponentImport.ts"))
            File.WriteAllText($"{path}/gridComponentImport.ts", _value);
    }
    private static void GenerateRoute(string componentName, string path)
    {
        string _value = $@"import {{ Routes }} from '@angular/router';
import {{ authGuardGuard }} from '../../../Shared/AuthGuard/auth-guard.guard';
import {{ {componentName}Component }} from './{componentName}.component';
import {{ Create{componentName}Component }} from './Create{componentName}/Create{componentName}.component';
import {{ StaticFunctions }} from '../../../Shared/Services/StaticFunctions';

export default [
{{path:'',component: {componentName}Component}},
{{path:'create',component: Create{componentName}Component,canActivate: [authGuardGuard], data: {{ animation: StaticFunctions.GetUUID() }} }},
{{path:'update/:{componentName}Id',component: Create{componentName}Component,canActivate: [authGuardGuard], data: {{ animation: StaticFunctions.GetUUID() }}}},
] as Routes;
";
        string FileName = componentName + ".route.ts";
        string FilePath = Path.Combine(path, FileName);

        if (!File.Exists(FilePath))
        {
            File.WriteAllText(FilePath, _value);
        }
    }

}




