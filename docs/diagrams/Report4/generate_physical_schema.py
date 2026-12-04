"""Generate Report 4 §2.3 from the pinned Git snapshot, with no application or database access."""
from collections import defaultdict
import json
from pathlib import Path
import re
import subprocess
import sys

BACKEND = "ab14aa5a"
WINDOWS = "768fbe8261e0ed67e0a9fa2d3c06bc067754c0ed"
API = "EchoProtocol.Backend/src/EchoProtocol.Api"
MIG = f"{API}/Migrations"
SNAPSHOT = f"{MIG}/AppDbContextModelSnapshot.cs"
URL = "https://github.com/lamthanhphuc/ECHO-PROTOCOL"
GIT = ["git"]
GROUPS = {
    "Identity and access": "Users RefreshSessions UserAgreementAcceptances AdminModerationActions ChatWordPolicies",
    "Economy and inventory": "Wallets WalletTransactions ShopItems ShopPriceProposal PurchaseTransactions InventoryItems PlayerLoadoutItems ProgressionCosmeticGrants AdminExperienceGrants",
    "Payments": "PaymentOrders PaymentCheckouts PaymentProviderEvents PaymentFulfillments",
    "Matches and rewards": "RoomSessions MatchAuthorityBindings MatchPlayerBindings MatchResults MatchResultPlayers MatchRewardGrants RewardConfigurations SalvageCheckpoints",
    "Profiles and configuration": "PlayerProfiles PlayerAIProfiles TeamProfiles MatchScores MatchProfileProcessingJobs ProfileTuningVersions RemoteFixedBalanceVersions RemoteFixedBalanceAuditEntries",
    "Adaptive Experience Director": "AEDDirectorDecisionsV1 AEDPhase8VerifiedSourcesV1 AEDV02Cancellations AEDV02ClientObservations AEDV02Decisions AEDV02SceneContents AEDV02SkillObservations AEDV02VerifiedSources AdaptiveConfigurationVersions AdaptiveInputSnapshots AdaptiveInputSnapshotPlayers ScenarioAdaptivePlansV2 ScenarioApplyReceipts ScenarioConfigs ScenarioContentDefinitions ScenarioDecisions",
}
STR = r'"(?:[^"\\]|\\.)*"'
ENTITY = r'modelBuilder\.Entity\("([^"]+)", b =>\s*\{\n(.*?)^\s{16}\}\);'
PROP = rf'^\s+b\.Property<([^>]+)>\(({STR})\)((?:{STR}|[^";])+);'
ON_DELETE = {"Cascade":"CASCADE","SetNull":"SET NULL","Restrict":"RESTRICT","NoAction":"NO ACTION","ClientSetNull":"NO ACTION","ClientCascade":"NO ACTION","ClientNoAction":"NO ACTION"}
TRIGGERS = {
    "RemoteFixedBalanceVersions": ("trg_rfb_guard_version", "Protects immutable configuration version data.", "20261104150346_AddRemoteFixedBalanceV1.cs"),
    "MatchAuthorityBindings": ("trg_rfb_guard_match_context", "Protects locked gameplay context. AddRewardProgressionV3 updates the trigger function.", "20261104150346_AddRemoteFixedBalanceV1.cs"),
    "AdminModerationActions": ("trg_admin_moderation_immutable", "Preserves moderation history.", "20261106074647_AddAdminModerationActions.cs"),
    "RemoteFixedBalanceAuditEntries": ("trg_remote_fixed_audit_immutable", "Preserves configuration audit history.", "20261106040742_AddRemoteFixedAdminAudit.cs"),
}
def git(*args):
    return subprocess.check_output(GIT+list(args), encoding="utf-8")
def source(path, line=None):
    return f"{URL}/blob/{BACKEND}/{path}" + (f"#L{line}" if line else "")
def named(raw):
    return tuple(json.loads(v) for v in re.findall(STR,raw))
def args(raw, fn):
    m=re.search(r'\.'+fn+r'\(',raw)
    if m is None:return None
    depth=1
    tail=raw[m.end():]
    for item in re.finditer(STR+r"|[()]",tail):
        if item[0]=="(":depth+=1
        if item[0]==")":
            depth-=1
            if depth==0:return tail[:item.start()]
    raise ValueError(fn)
def call(raw,fn):
    found=args(raw,fn)
    return () if found is None else named(found)
def code(s):
    return chr(96)+str(s)+chr(96)
def names(seq):
    return ", ".join(map(code,seq))
def row(*values):
    return "| "+" | ".join(str(x).replace("|","\\|").replace("\n"," ") for x in values)+" |"
def tidy(s):
    return " ".join(s.split())

def generate(path):
    blob=git("rev-parse",f"{BACKEND}:{SNAPSHOT}").strip()
    assert blob==git("rev-parse",f"{WINDOWS}:{SNAPSHOT}").strip()
    data=git("show",f"{BACKEND}:{SNAPSHOT}")
    groups={t:g for g,ts in GROUPS.items() for t in ts.split()}
    shapes={}
    links=defaultdict(list)
    for m in re.finditer(ENTITY,data,re.M|re.S):
        entity, body=m.groups()
        table=call(body,"ToTable")
        if table:
            assert entity not in shapes
            shapes[entity]=(table[0],body,data.count("\n",0,m.start())+1)
        if "b.HasOne(" in body:
            links[entity].append(body)
    assert len(shapes)==data.count("b.ToTable(")
    assert {n for n,_,_ in shapes.values()}==set(groups)
    inferred_keys=defaultdict(set)
    for blocks in links.values():
        for body in blocks:
            for m in re.finditer(r"\bb\.HasOne\(([^;]+)\);",body,re.S):
                relation=".HasOne("+m[1]+")"
                principal=call(relation,"HasOne")[0]
                key=call(relation,"HasPrincipalKey")
                if key and key[0]==principal:key=key[1:]
                if key and key!=call(shapes[principal][1],"HasKey"):
                    inferred_keys[principal].add(key)
    counts=defaultdict(int)
    detail=defaultdict(list)
    for ent,(name,body,line) in shapes.items():
        out=detail[groups[name]]
        cls=ent.rsplit(".",1)[1]
        out += [f"### {name}","",f"EF entity {code(cls)}. [Model snapshot]({source(SNAPSHOT,line)}).","",
                "| Column | PostgreSQL type | Nullable | Database default or identity |","|---|---|---|---|"]
        props={}
        key_props=set(call(body,"HasKey"))
        for found in re.findall(r"\bb\.HasAlternateKey\(([^;]+)\);",body,re.S):
            key_props.update(call(".HasAlternateKey("+found+")","HasAlternateKey"))
        key_props.update(k for key in inferred_keys[ent] for k in key)
        identities=named(" ".join(re.findall(r"UseIdentityByDefaultColumn\(.*?\);",body)))
        for item in re.finditer(PROP,body,re.M|re.S):
            clr,raw,chain=item.groups()
            prop=json.loads(raw)
            column=(call(chain,"HasColumnName") or (prop,))[0]
            types=call(chain,"HasColumnType")
            assert len(types)==1,(name,clr,prop,chain)
            dtype=types[0]
            null=(clr.endswith("?") or clr in ("string","byte[]")) and ".IsRequired(" not in chain and prop not in key_props
            default=args(chain,"HasDefaultValue")
            default_sql=call(chain,"HasDefaultValueSql")
            if prop in identities: initial="GENERATED BY DEFAULT AS IDENTITY"
            elif default_sql: initial=code(tidy(default_sql[0]))
            elif default is not None: initial=code(json.loads(default) if default.startswith('"') else default.rstrip("mMLfFdD"))
            else: initial="—"
            props[prop]=(column,null)
            counts["columns"]+=1
            out.append(row(code(column),code(dtype),"YES" if null else "NO",initial))
        assert len(props)==len(re.findall(r"^\s+b\.Property<",body,re.M))
        pk=call(body,"HasKey")
        assert pk and all(not props[k][1] for k in pk),name
        out += ["",f"- Primary key: {names(props[k][0] for k in pk)}."]
        explicit_keys={call(".HasAlternateKey("+k+")","HasAlternateKey") for k in re.findall(r"\bb\.HasAlternateKey\(([^;]+)\);",body,re.S)}
        for key in sorted(inferred_keys[ent]-explicit_keys):
            out.append(f"- Alternate key: {names(key)} (principal key in the relationship mapping).")
            counts["relationship-defined alternate keys"]+=1
        for part in links[ent]:
            for rel in re.finditer(r"\bb\.HasOne\(([^;]+)\);",part,re.S):
                chain=".HasOne("+rel[1]+")"
                principal=call(chain,"HasOne")[0]
                ptable, pbody,_=shapes[principal]
                fk=call(chain,"HasForeignKey")
                pk1=call(chain,"HasPrincipalKey")
                if fk[0]==ent:fk=fk[1:]
                if pk1 and pk1[0]==principal:pk1=pk1[1:]
                pk1=pk1 or call(pbody,"HasKey")
                assert len(fk)==len(pk1)
                is_optional=any(props[k][1] for k in fk)
                assert not (is_optional and ".IsRequired(" in chain), (name,fk)
                on_delete=args(chain,"OnDelete")
                behavior=ON_DELETE[on_delete.rsplit(".",1)[-1]] if on_delete else ("NO ACTION" if is_optional else "CASCADE")
                cardinal="0..1" if ".WithOne(" in chain else "0..*"
                explicit=call(chain,"HasConstraintName")
                tag=f" {code(explicit[0])}" if explicit else ""
                out.append(f"- Foreign key{tag}: {names(props[k][0] for k in fk)} → {code(ptable)} ({names(pk1)}). Per dependent: {'0..1' if is_optional else '1'} principal. Per principal: {cardinal} dependents. ON DELETE {behavior}, ON UPDATE NO ACTION.")
                counts["foreign keys"]+=1
        for m in re.finditer(r"\bb\.(HasIndex|HasAlternateKey)\(([^;]+)\);",body,re.S):
            kind,raw=m.groups()
            chain="."+kind+"("+raw+")"
            cols=call(chain,kind)
            declared=call(chain,"HasDatabaseName") or call(chain,"HasName")
            tag=f" {code(declared[0])}" if declared else ""
            filt=call(chain,"HasFilter")
            suffix=f" WHERE {code(tidy(filt[0]))}" if filt else ""
            desc=args(chain,"IsDescending")
            if desc is not None:suffix+=f" [descending options: {code(desc)}]"
            label="Alternate key" if kind=="HasAlternateKey" else "Unique index" if ".IsUnique(" in chain else "Index"
            out.append(f"- {label}{tag}: {names(props[k][0] for k in cols)}{suffix}.")
            counts["alternate keys" if kind=="HasAlternateKey" else "indexes"]+=1
        for ck in re.finditer(rf"\.HasCheckConstraint\(({STR}),\s*({STR})\)",body):
            ck_name, sql=map(json.loads,ck.groups())
            out.append(f"- CHECK {code(ck_name)}: {code(tidy(sql))}.")
            counts["checks"]+=1
        if trigger:=TRIGGERS.get(name):
            tg,why,migration=trigger
            up=git("show",f"{BACKEND}:{MIG}/{migration}").split("protected override void Down")[0]
            event=re.search(r"CREATE TRIGGER "+re.escape(tg)+r"\s+(BEFORE [A-Z ]+?)\s+ON",up)
            assert event
            out.append(f"- Trigger {code(tg)} ({event[1]}). {why} [Migration]({source(f'{MIG}/{migration}')}).")
            counts["triggers"]+=1
        out.append("")
    for key,method in (("foreign keys","b.HasOne("),("indexes","b.HasIndex("),("checks",".HasCheckConstraint("),("alternate keys","b.HasAlternateKey(")):
        assert counts[key]==data.count(method),key
    totals=", ".join(f"{count} {key}" for key,count in sorted(counts.items()))
    out=[
        "# ECHO PROTOCOL physical database schema","",
        "Report 4 §2.3. Generated on 2026-12-04 using Python 3 and Git from the EF Core 8.0.11 model snapshot, migrations and MongoDB driver mappings.",
        f"- Backend {code(git('rev-parse',BACKEND).strip())}. Windows candidate {code(WINDOWS)}. Both point to the same snapshot blob {code(blob)}.",
        f"- PostgreSQL: {len(shapes)} mapped application tables, {totals}. EF migration history is system metadata outside the application total.",
        "- A dash in the default column denotes no declared database default. Explicit index and constraint names are shown where supplied by the model. Primary and alternate keys have index support in addition to the model index count.",
        "- Types include declared lengths, precision and scale. This is the source-derived expected migrated schema. Live database parity was not checked.",
        f"- [DbContext]({source(f'{API}/Data/AppDbContext.cs')}) · [EF migrations]({URL}/tree/{BACKEND}/{MIG}) · [Database setup notes](../../DB_SCHEMA.md) · [Salvage SQL]({URL}/tree/{BACKEND}/EchoProtocol.Backend/deploy/sql).","",
    ]
    for key in GROUPS:out += [f"## {key}","",*detail[key]]
    out += mongo()
    path.write_text("\n".join(out).rstrip()+"\n",encoding="utf-8",newline="\n")
    print(len(shapes),totals)

def mongo():
    folder=f"{API}/Data/Telemetry"
    settings=git("show",f"{BACKEND}:{API}/Configurations/MongoDbSettings.cs")
    prefix,=re.findall(r'TelemetryCollectionName.+?=\s*"([^"]+)"',settings)
    repo=f"{folder}/MongoTelemetryEventRepository.cs"
    repository=git("show",f"{BACKEND}:{repo}")
    assert 'TelemetryCollectionName + "_match_state"' in repository
    bson={"Guid":"binary UUID subtype 4","long":"Int64","bool":"Boolean","string":"String","DateTime":"BSON Date (UTC)","BsonDocument":"embedded BSON document"}
    out=["## MongoDB telemetry","","Collection names follow the configured telemetry name. The model below uses the shipped default. PostgreSQL IDs correlate at the application layer. MongoDB enforces the collection indexes; the telemetry service checks event shape, ordering and authority.",""]
    for collection,model in ((prefix,"TelemetryEventDocument"),(prefix+"_match_state","TelemetryMatchStateDocument")):
        path=f"{folder}/{model}.cs"
        doc=git("show",f"{BACKEND}:{path}")
        fields={}
        rows=[]
        for attr,clr,prop in re.findall(r"((?:[ \t]+\[[^\n]+\]\n)+)\s*public (\w+\??) (\w+) ",doc):
            field="_id" if "BsonId" in attr else named(attr)[0]
            fields[prop]=field
            presence="Unique _id" if field=="_id" else "Omitted when null" if "BsonIgnoreIfNull" in attr else "Nullable" if clr.endswith("?") else "Written by service"
            detail="Event-specific fields validated at ingestion" if field=="valueJson" else "—"
            rows.append(row(code(field),bson[clr.rstrip("?")],presence,detail))
        assert len(rows)==len(re.findall(r"\bpublic (?:Guid|long|bool|string|DateTime|BsonDocument)\?? \w+ \{ get;",doc))
        out += [f"### {collection}","",f"[BSON document mapping]({source(path)}).","","| Field | BSON type | Presence | Notes |","|---|---|---|---|",*rows,""]
        if model=="TelemetryEventDocument": event_fields=fields
    out += ["### Collection indexes","",f"[MongoDB repository index definitions]({source(repo)}). Both collections have the standard unique _id index.","","| Name | Ordered keys | Constraint | Purpose |","|---|---|---|---|"]
    why={"IX_Telemetry_MatchId_Ts":"Match timeline","IX_Telemetry_UserId_Ts":"Player telemetry history","IX_Telemetry_EventType":"Event-category lookup","UX_Telemetry_MatchId_EventSequence":"Prevent replay of an accepted sequence number within a match"}
    for idx in re.findall(r"new CreateIndexModel<TelemetryEventDocument>\((.*?)\);",repository,re.S):
        name,=re.findall(r'Name = "([^"]+)"',idx)
        keys=", ".join(f"{code(event_fields[k])} ({dr.lower()})" for dr,k in re.findall(r"\.(Ascending|Descending)\(e => e\.(\w+)\)",idx))
        partial=re.search(r"\.Exists\(\s*e => e\.(\w+)\)",idx)
        constraint=f"Unique, partial where {code(event_fields[partial[1]])} exists" if partial else "Non-unique"
        out.append(row(code(name),keys,constraint,why[name]))
    assert len([line for line in out if line.startswith("| "+chr(96)+"IX_") or line.startswith("| "+chr(96)+"UX_")])==len(why)
    out += ["","## Business-rule enforcement","","- BR-09. Unique grants prevent duplicate persistence. The match and reward services validate authority, eligibility and settle balances.",
            "- BR-10. Unique payment and fulfillment references protect against replay. A check requires exactly one eligible fulfillment target. The service verifies provider evidence and order terms.",
            "- BR-13. The composite loadout FK binds ownership. Services enforce purchase and equipment eligibility.",
            "- BR-14. A partial unique index and triggers protect activation and pinned context. The service authorizes changes.",
            "- BR-16. Indexes identify a decision and plan revision. The AED service verifies application evidence and reconciles receipts.",
            "- Salvage. Checkpoint owners, revisions and pinned rules are validated by the application. The rules identifier has no relational FK.",""]
    return out

if __name__=="__main__":
    a=sys.argv[1:]
    if a and a[0]=="--rtk":
        GIT[:0]=["rtk","proxy"]
        a=a[1:]
    generate(Path(a[0]) if a else Path(__file__).with_name("Physical_Schema.md"))
