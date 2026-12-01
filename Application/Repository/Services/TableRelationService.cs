using Application.Core.TableRelation_core.Queries;
using Newtonsoft.Json;
using Tool_Utility.Encryption;

namespace Application.Repository.Services;

public class TableRelationService : BaseRepository<TableRelation>
{
    private DapperRepository DapperRepository;

    public TableRelationService(IApplicationDbContext context, IMapper mapper, DapperRepository dapperRepository) :
        base(context, mapper)
    {
        DapperRepository = dapperRepository;
    }

    private async Task<List<RelationData>> GetRelations(Guid ReportGUID, Guid TargetTableGUID)
    {
        List<ReportTable> ParentTables = db.ReportTable.Where(a => a.ReportGUID == ReportGUID).ToList();
        Guid ReportTargetField = db.Report.First(a => a.GUID == ReportGUID).TargetTableGUID;
        ParentTables.Add(new ReportTable() { GUID = Guid.Empty, ParentTableGUID = ReportTargetField });

        List<RelationData> relationDatas = new List<RelationData>();
        List<RelationData> Result = new List<RelationData>();

        foreach (var Table in ParentTables)
        {
            List<RelationData> data = (await DapperRepository.GetAllAsync<RelationData>(
                "exec GetRelation @ReportTableGUID,@StartGUID,@EndGUID",
                new List<DapperParam>()
                {
                    new DapperParam() { Name = "StartGUID", Value = Table.ParentTableGUID },
                    new DapperParam() { Name = "EndGUID", Value = TargetTableGUID },
                    new DapperParam() { Name = "ReportTableGUID", Value = Table.GUID },
                })).ToList();
            relationDatas.AddRange(data);
        }

        relationDatas = relationDatas.Distinct().ToList();

        foreach (RelationData relationData in relationDatas)
        {
            // int RelationCount = (await DapperRepository.GetAllAsync<int>(
            //     $"select COUNT(*) from ReportTable where TableRelationGUID in ({relationData.TableRelationJson.Replace("[", "").Replace("]", "").Replace("\"", "'")}) and ReportTable.ReportGUID=@ReportGUID",
            //     new List<DapperParam>()
            //     {
            //         new DapperParam() { Name = "ReportGUID", Value = ReportGUID }
            //     })).First();
            // if (RelationCount > 0)
            // {
            //     continue;
            // }

            relationData.TablePath = JsonConvert.DeserializeObject<List<Guid>>(relationData.TablePathJson);
            relationData.TableRelation = JsonConvert.DeserializeObject<List<Guid>>(relationData.TableRelationJson);

            Result.AddRange(relationData);
        }

        List<RelationData> LastResult = new List<RelationData>();
        foreach (var obj in Result)
        {
            bool isSubset = false;

            foreach (var other in Result)
            {
                if (obj == other) continue;

                
                if (obj.TableRelation.First()!=other.TableRelation.First() && obj.TableRelation.Any(g => other.TableRelation.First() == g))
                {
                    isSubset = true;
                    break;
                }
            }

            if (!isSubset)
            {
                LastResult.Add(obj);
            }
        }

        return LastResult.Distinct().ToList();
    }

    public async Task<List<TableRelationGetRelationsDTO>> GetNewReportTables(Guid ReportGUID, Guid TargetTableGUID)
    {
        List<RelationData> relationDatas =
            await GetRelations(ReportGUID, TargetTableGUID);

        List<TableRelationGetRelationsDTO> Data = new List<TableRelationGetRelationsDTO>();

        Report? report = db.Report.Include(a => a.TargetTable).FirstOrDefault(a =>
            a.GUID == ReportGUID);

        List<ReportTable> reportTables =
            db.ReportTable.Where(a => a.ReportGUID == ReportGUID).ToList();

        reportTables.Add(new ReportTable()
        {
            ParentTableAlias = report.TargetTable.EnName,
            GUID = Guid.Empty,
            Level = 1,
            ParentTableGUID = report.TargetTable.GUID
        });

        foreach (RelationData relationData in relationDatas)
        {
            TableRelationGetRelationsDTO Item = new TableRelationGetRelationsDTO()
            {
                Level = relationData.Level,
                Start = relationData.ReportTableGUID,
                ReportTables = new List<ReportTable>()
            };

            Guid CurrentTableGUID = relationData.ReportTableGUID;
            ReportTable FirstReportTable = reportTables.First(a => a.GUID == CurrentTableGUID);
            Item.Path = FirstReportTable.ParentTableAlias + "===>";

            foreach (var TableRelationGUID in relationData.TableRelation)
            {
                TableRelation tableRelation = Table.Include(a => a.SrcTable)
                    .Include(a => a.DestTable).First(a => a.GUID == TableRelationGUID);

                ReportTable _rt = reportTables.First(a => a.GUID == CurrentTableGUID);


                bool IsParent = tableRelation.DestTableGUID == _rt.ParentTableGUID;
                string ParentTableAlias = (IsParent) ? tableRelation.SrcTable.EnName : tableRelation.DestTable.EnName;

                int Index = 0;
                bool CheckName = true;
                while (CheckName)
                {
                    string Check = ParentTableAlias + ((Index > 0) ? Index : "");
                    bool Exist = reportTables.Any(a => a.ParentTableAlias == Check);
                    if (Exist == false)
                    {
                        if (Index > 0)
                        {
                            ParentTableAlias = Check;
                        }

                        CheckName = false;
                    }
                    else
                    {
                        Index++;
                    }
                }

                if (IsParent)
                {
                    Item.Path +=
                        $"({(tableRelation.DestTable.EnName)}.{tableRelation.DestKey} <> {(tableRelation.SrcTable.EnName)}.{tableRelation.SrcKey}) => \r\n";
                }
                else
                {
                    Item.Path +=
                        $"({(tableRelation.SrcTable.EnName)}.{tableRelation.SrcKey}<>{(tableRelation.DestTable.EnName)}.{tableRelation.DestKey}) => \r\n";
                }

                ReportTable NewReportTable = new ReportTable()
                {
                    ReportGUID = ReportGUID,
                    ParentColumnName = (IsParent) ? tableRelation.SrcKey : tableRelation.DestKey,
                    ChildColumnName = (IsParent == false) ? tableRelation.SrcKey : tableRelation.DestKey,
                    ChildTableAlias = _rt.ParentTableAlias,
                    Level = _rt.Level + 1,
                    ParentTableAlias = ParentTableAlias,
                    ParentTableGUID = (IsParent) ? tableRelation.SrcTableGUID : tableRelation.DestTableGUID,
                    ChildTableGUID = (IsParent == false) ? tableRelation.SrcTableGUID : tableRelation.DestTableGUID,
                    TableRelationGUID = TableRelationGUID,
                    GUID = Guid.NewGuid()
                };
                Item.ReportTables.Add(NewReportTable);
                reportTables.Add(NewReportTable);
                CurrentTableGUID = NewReportTable.GUID;
            }

            Item.Path = Item.Path.Substring(0, Item.Path.Length - 6);
            Item.Hash = Encryption.SHA256Hash(Item.Path);
            Data.Add(Item);
        }

        Data = Data.OrderBy(a => a.Level).ToList();
        return Data;
    }
}

public class RelationData
{
    public string TablePathJson { get; set; }
    public string TableRelationJson { get; set; }
    public List<Guid> TablePath { get; set; }
    public List<Guid> TableRelation { get; set; }
    public int Level { get; set; }
    public Guid ReportTableGUID { get; set; }
    public string ReportTableAlias { get; set; }
}