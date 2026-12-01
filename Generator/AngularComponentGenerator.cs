using System.Reflection;
using System.Text;
using Domain.Attributes;
using Newtonsoft.Json.Linq;
using static Google.Protobuf.Reflection.SourceCodeInfo.Types;

namespace Generator;

public class AngularComponentGenerator
{
    private readonly List<Type> entities;
    private string AngularPath;
    private string operationId;
    private string ComponentName = "";
    private JObject Data;
    private JToken Api;
    private string DTOName = "";
    private Type _entity;
    bool hasFolder = false;
    List<string> imports = new List<string>() { "PanelModule", "FormsModule", "ButtonModule" };
    public AngularComponentGenerator(List<Type> entities, string AngularPath, string operationId, string ComponentName, string folderPath)
    {
        hasFolder = !string.IsNullOrEmpty(folderPath);
        this.entities = entities;
        this._entity = entities.FirstOrDefault(x => x.Name == ComponentName.Replace("Create", "").Trim());
        this.AngularPath = AngularPath;
        this.operationId = operationId;
        this.ComponentName = ComponentName;

    }
    private string _appName = string.Empty;
    public void CreateComponent(string appName)
    {
        this._appName = appName;
        GetJson();
        FindOperationById();
        GenerateInputHtml();
        GenerateTs(appName);
        Generate_scss();
    }

    private void GetJson()
    {
        string JsonPath = Path.Combine(Path.GetDirectoryName(Assembly.GetEntryAssembly().Location),
            "../../../../web/wwwroot/api/specification.json");
        string Json = File.ReadAllText(JsonPath);
        JObject JObject = JObject.Parse(Json);
        Data = JObject;
    }

    void FindOperationById()
    {
        var paths = Data["paths"];

        if (paths != null)
        {
            foreach (var path in paths)
            {
                foreach (var method in path.First)
                {
                    if (method.First["operationId"]?.ToString() == operationId)
                    {
                        Api = method.First;
                        return;
                    }
                }
            }
        }

        throw new Exception("operationId not found");
    }

    List<DTOField> GetDTO(JToken Api)
    {
        DTOName = Api["requestBody"]["content"]["application/json"]["schema"]["$ref"].ToString()
           .Replace("#/components/schemas/", "");

        JToken DTO = Data["components"]["schemas"][DTOName]["properties"];

        List<DTOField> fields = new List<DTOField>();
        foreach (JProperty property in DTO.Children<JProperty>())
        {
            string key = property.Name;
            string propName = property.Value["PropName"]?.ToString();
            string? type = property.Value["type"]?.ToString().ToLower();
            string? format = property.Value["format"]?.ToString().ToLower();
            long? MaxLenght = long.Parse(property.Value["MaxLenght"]?.ToString() ?? "0");
            long? MinLenght = long.Parse(property.Value["MinLenght"]?.ToString() ?? "0");
            long? MaxNumber = long.Parse(property.Value["MaxNumber"]?.ToString() ?? "0");
            long? MinNumber = long.Parse(property.Value["MinNumber"]?.ToString() ?? "0");
            fields.Add(new DTOField()
            {
                MaxLenght = MaxLenght,
                MinLenght = MinLenght,
                MaxNumber = MaxNumber,
                MinNumber = MinNumber,
                key = key,
                propName = propName,
                type = (string.IsNullOrWhiteSpace(format)) ? type : format
            });
        }

        return fields;
    }
    public static string ToLowerFirstChar(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        // اگر طول رشته ۱ باشد، فقط کافیست آن را کوچک کنیم
        if (input.Length == 1)
            return input.ToLowerInvariant();

        // تغییر کاراکتر اول + اتصال به باقی‌مانده رشته
        return char.ToLowerInvariant(input[0]) + input.Substring(1);
    }
    private string GetHTMLTag(DTOField field)
    {

        string tag = "";
        bool hasRelation = false;
        string _relationtable = string.Empty;
        string _relationColumn = string.Empty;
        var propConfig = this._entity.GetProperties().Where(x => string.Equals(x.Name, field.key, StringComparison.InvariantCultureIgnoreCase)).FirstOrDefault()!.GetCustomAttribute<PropConfig>();
        if (!string.IsNullOrEmpty(propConfig.Relation))
        {
            hasRelation = true;
            if (!string.IsNullOrEmpty(propConfig.Relation))
            {
                _relationtable = propConfig.Relation;
                var relation = entities.FirstOrDefault(x => x.Name == _relationtable);
                var className = relation.GetCustomAttribute<ClassName>();
                if (className != null)
                {
                    if (!string.IsNullOrEmpty(className.ColumnName))
                        _relationColumn = className.ColumnName;
                }
            }
        }
        switch (field.type.ToLower())
        {

            case "string":
                {

                    string MaxLenght = "";
                    if (field.MaxLenght != 256)
                    {
                        MaxLenght = @$"[maxlength]=""{field.MaxLenght}""";
                    }
                    string MinLenght = "";
                    if (field.MinLenght > 0)
                    {
                        MinLenght = @$"[minlength]=""{field.MinLenght}""";
                    }
                    if (!imports.Any(x => x == "InputStringComponent"))
                    {
                        if (!hasFolder)
                            _refs.AppendLine("import { InputStringComponent } from '../../../../Shared/Components/input-string/input-string.component';");
                        else
                            _refs.AppendLine("import { InputStringComponent } from '../../../../../Shared/Components/input-string/input-string.component';");

                    }
                    imports.Add("InputStringComponent");
                    tag = @$"            <div class=""col-span-12 md:col-span-6 lg:col-span-4 xl:col-span-3"">
                <app-input-string
                [Label]=""'{field.propName}'""
                [Placeholder]=""'{field.propName}'""
                [ReadOnly]=""false""
                [Required]=""true""
                [Data]=""{DTOName}.{field.key}""
                (DataValueChange)=""{DTOName}.{field.key}=$event""
                [Submitted]=""Form.submitted""
                {MaxLenght}
                {MinLenght}
                ></app-input-string>
            </div>";
                    break;
                }
            case "int32":
            case "int64":
            case "integer":
            case "double":
            case "float":
            case "decimal":
            case "byte":
                {
                    string MaxNumber = "";
                    if (field.MaxNumber != long.MaxValue)
                    {
                        MaxNumber = @$"[maxlength]=""{field.MaxNumber}""";
                    }
                    string MinNumber = "";
                    if (field.MinNumber > 0)
                    {
                        MinNumber = @$"[minlength]=""{field.MinNumber}""";
                    }
                    if (!imports.Any(x => x == "InputNumberComponent"))
                    {
                        if (!hasFolder)
                            _refs.AppendLine("import { InputNumberComponent } from '../../../../Shared/Components/input-number/input-number.component';");
                        else
                            _refs.AppendLine("import { InputNumberComponent } from '../../../../../Shared/Components/input-number/input-number.component';");

                    }
                    imports.Add("InputNumberComponent");
                    tag = $@"            <div class=""col-span-12 md:col-span-6 lg:col-span-4 xl:col-span-3"">
                <app-input-number
                    [Label]=""'{field.propName}'""
                    [Placeholder]=""'{field.propName}'""
                    [ReadOnly]=""false""
                    [Required]=""true""
                    [useGrouping]=""false""
                    [Data]=""{DTOName}.{field.key}""
                    (DataValueChange)=""{DTOName}.{field.key}=$event""
                    [Submitted]=""Form.submitted""
                    {MaxNumber}
                    {MinNumber}
                ></app-input-number>
            </div>";
                    break;
                }

            case "boolean":
                {
                    if (!imports.Any(x => x == "CheckboxComponent"))
                    {
                        if (!hasFolder)
                            _refs.AppendLine("import { CheckboxComponent } from '../../../../Shared/Components/checkbox/checkbox.component';");
                        else
                            _refs.AppendLine("import { CheckboxComponent } from '../../../../../Shared/Components/checkbox/checkbox.component';");

                    }
                    imports.Add("CheckboxComponent");
                    tag = $@"            <div class=""col-span-12 md:col-span-6 lg:col-span-4 xl:col-span-3"">
                <app-checkbox
                    [Label]=""'{field.propName}'""
                    [Data]=""{DTOName}.{field.key}""
                    (DataValueChange)=""{DTOName}.{field.key}=$event""
                ></app-checkbox>
            </div>";
                    break;
                }
            case "date-time":
            case "date":
                {
                    if (!imports.Any(x => x == "DateInputComponent"))
                    {
                        if (!hasFolder)
                            _refs.AppendLine("import { DateInputComponent } from '../../../../Shared/Components/date-input/date-input.component';");
                        else
                            _refs.AppendLine("import { DateInputComponent } from '../../../../../Shared/Components/date-input/date-input.component';");

                    }
                    imports.Add("DateInputComponent");
                    tag = $@"            <div class=""col-span-12 md:col-span-6 lg:col-span-4 xl:col-span-3"">
                <app-date-input
                    [Label]=""'{field.propName}'""
                    [ReadOnly]=""false""
                    [Required]=""true""
                    [Data]=""{DTOName}.{field.key}""
                    (DataValueChange)=""{DTOName}.{field.key}=$event""
                    [Submitted]=""Form.submitted""
                ></app-date-input>
            </div>";
                    break;
                }
            case "guid":
                {
                    if (!propConfig.IsFile)
                    {
                        if (!imports.Any(x => x == "DropdownComponent"))
                        {
                            if (!hasFolder)
                                _refs.AppendLine("import { DropdownComponent } from '../../../../Shared/Components/dropdown/dropdown.component';");
                            else
                                _refs.AppendLine("import { DropdownComponent } from '../../../../../Shared/Components/dropdown/dropdown.component';");

                        }
                        imports.Add("DropdownComponent");
                        tag = $@"            <div class=""col-span-12 md:col-span-6 lg:col-span-4 xl:col-span-3"">
                <app-dropdown
                    [Label]=""'{field.propName}'""
                    [ReadOnly]=""false""
                    [Required]=""true""
                    [Options]=""[]""
                    [OptionsUrl]=""'{_appName}/{_relationtable}/FindAll'""
                    (DataValueChange)=""{DTOName}.{field.key}=$event""
                    [Data]=""{DTOName}.{field.key}""
                    [DataIdName]=""'guid'""
                    [OptionName]=""'{ToLowerFirstChar(_relationColumn)}'""
                    [Submitted]=""Form.submitted""
                ></app-dropdown>
            </div>";
                    }
                    else
                    {
                        if (!imports.Any(x => x == "SingleFileUploadComponent"))
                        {
                            if (!hasFolder)
                                _refs.AppendLine("import { SingleFileUploadComponent } from '../../../../../Shared/Components/single-file-upload/single-file-upload.component';");
                            else
                                _refs.AppendLine("import { SingleFileUploadComponent } from '../../../../../../Shared/Components/single-file-upload/single-file-upload.component';");

                        }
                        imports.Add("SingleFileUploadComponent");
                        tag = $@"            <div class=""col-span-12 md:col-span-6 lg:col-span-4 xl:col-span-3"">
               <app-single-file-upload
                    [Label]=""'{field.propName}'""
                    [ReadOnly]=""false""
                    [Required]=""true""
                    (DataValueChange)=""{DTOName}.{field.key}=$event""
                    [Data]=""{DTOName}.{field.key}""
                    [Submitted]=""Form.submitted""
                ></app-single-file-upload>
            </div>";
                    }
                    break;
                }
        }

        return tag;
    }

    public void Generate_scss()
    {


        List<string> css = new List<string>();


        string Folder = Path.Combine(AngularPath, ComponentName);
        if (!Directory.Exists(Folder))
        {
            Directory.CreateDirectory(Folder);
        }
        string FileName = ComponentName + ".component.scss";
        string FilePath = Path.Combine(Folder, FileName);
        if (!File.Exists(FilePath))
        {
            File.WriteAllLines(FilePath, css);
        }

    }
    public void GenerateInputHtml()
    {

        string description = Api["description"].ToString();
        List<DTOField> DTOFields = GetDTO(Api);
        List<string> html = new List<string>();
        html.Add(@$"<p-panel [header]=""'{description}'"">
    <form #Form=""ngForm"">
        <div class=""grid grid-cols-12 gap-8"">");

        foreach (DTOField field in DTOFields)
        {
            string tag = GetHTMLTag(field);
            if (!string.IsNullOrWhiteSpace(tag))
            {
                html.Add(tag);
            }

        }


        html.Add(@$"        </div>
        <hr>
        <div class=""grid grid-cols-12 gap-8"">
            <div class=""col-span-6 text-center"">
                <p-button type=""Submit"" (onClick)=""Form.valid && (ChangePage?Update():Insert()) "" label=""ذخیره""
                    severity=""success"" />
            </div>
            <div class=""col-span-6 text-center"">
                <p-button type=""button"" (onClick)=""Back()"" routerLinkActive=""router-link-active"" label=""برگشت""
                    severity=""danger"" />
            </div>
        </div>
    </form>
</p-panel>");



        string Folder = Path.Combine(AngularPath, ComponentName);
        if (!Directory.Exists(Folder))
        {
            Directory.CreateDirectory(Folder);
        }
        string FileName = ComponentName + ".component.html";
        string FilePath = Path.Combine(Folder, FileName);
        if (!File.Exists(FilePath))
        {
            File.WriteAllLines(FilePath, html);
        }

    }
    StringBuilder _refs = new StringBuilder();
    public void GenerateTs(string appNAme)
    {
        imports = imports.Distinct().ToList();
        string tags = Api["tags"].First().ToString();
        List<string> TS = new List<string>();
        TS.Add(@$"
import {{ MessageService }} from 'primeng/api';
import {{Location}} from '@angular/common';
import {{StaticFunctions}} from '../../../../Shared/Services/StaticFunctions';
import {{ Component }} from '@angular/core';
import {{ FormsModule }} from '@angular/forms';
import {{ PanelModule }} from 'primeng/panel';
import {{ ButtonModule }} from 'primeng/button';
import {{ ActivatedRoute, Router }} from '@angular/router';
import {{{ComponentName.Replace("Create", "").Trim()}Client,Create{ComponentName.Replace("Create", "").Trim()}Command}} from '../../../../Services/{appNAme}-client';

{_refs.ToString()}
@Component({{
    selector: '{ComponentName}',
    imports: [{(string.Join(",", imports))}],
    providers:[{tags}Client],
    templateUrl: './{ComponentName}.component.html',
    styleUrl: './{ComponentName}.component.scss',
    standalone:true
}})
export class {ComponentName}Component {{
    {DTOName}:{DTOName}=new {DTOName}();
    ChangePage: boolean = false;
    constructor(private _loc:Location,private {tags}Client:{tags}Client,
        private MessageService: MessageService,
        private ActivatedRoute: ActivatedRoute,
        private Router: Router) {{
        if (StaticFunctions.GetFormUrl() == '') {{
            this.ChangePage = true;
            this.ActivatedRoute.paramMap.subscribe(params => {{
                let guid = params.get('{ComponentName.Replace("Create", "").Trim()}Id') || '';
                this.LoadData(guid)
            }});
        }}
    }}
    LoadData(guid: string) {{
        this.{tags}Client.get{tags}ById(guid).subscribe(Data => {{
            this.{DTOName} = Data;
        }})
    }}

    Insert() {{
        this.{tags}Client.create{tags}(this.{DTOName}).subscribe(Data => {{
            StaticFunctions.ShowSuccess(this.MessageService);
            this.Back();
        }})
    }}
    Update() {{
        this.{tags}Client.update{tags}(this.{DTOName}).subscribe(Data => {{
            StaticFunctions.ShowSuccess(this.MessageService);
            this.Back();
        }})
    }}

    Back() {{
       this._loc.back()
    }}
}}

");

        string Folder = Path.Combine(AngularPath, ComponentName);
        if (!Directory.Exists(Folder))
        {
            Directory.CreateDirectory(Folder);
        }
        string FileName = ComponentName + ".component.ts";
        string FilePath = Path.Combine(Folder, FileName);

        if (!File.Exists(FilePath))
        {
            File.WriteAllLines(FilePath, TS);
        }
    }
}

