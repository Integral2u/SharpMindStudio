using SharpMind.Studio.Core.Agents;
using SharpMind.Studio.Core.Work;

namespace SharpMind.Studio.Core.Company;

/// <summary>Ready-made company staff. The template is editable after creation.</summary>
public static class CompanyTemplates
{
    public sealed record Template(
        string Id,
        string Name,
        string Description,
        CompanyDocument Document,
        StudioAgentsDocument Agents);

    public static Template EntertainmentGame(string companyName = "Entertainment Studio")
    {
        var agents = new StudioAgentsDocument();
        var roles = new List<CompanyRole>();
        var units = new List<CompanyUnit>();

        StudioAgentDefinition Agent(
            string name,
            string title,
            string rules,
            string deliverable)
        {
            var agent = new StudioAgentDefinition
            {
                Id = Guid.NewGuid().ToString("n"),
                Name = name,
                Description = title,
                Rules = rules,
                Specialty = title,
                ModelChain =
                [
                    new AgentModelChoice { Kind = AgentModelKind.Inherit },
                ],
                Permissions = new WorkPermissions
                {
                    Read = WorkPermission.Always,
                    Write = WorkPermission.Always,
                    Delete = WorkPermission.Ask,
                    Web = WorkPermission.Ask,
                },
                MaxToolCalls = 20,
                TtlMinutes = 60,
            };
            agents.Agents.Add(agent);
            return agent;
        }

        CompanyRole Role(
            StudioAgentDefinition agent,
            string id,
            string unitId,
            string? reportsTo,
            string scope,
            CompanyAuthority authority = CompanyAuthority.AskWhenUnsure)
        {
            var role = new CompanyRole
            {
                Id = id,
                AgentId = agent.Id,
                Title = agent.Description,
                UnitId = unitId,
                ReportsToRoleId = reportsTo,
                Authority = authority,
                DeliverableScope = scope,
            };
            roles.Add(role);
            return role;
        }

        CompanyUnit Unit(
            string id,
            string name,
            string mission,
            string? parent,
            string? manager,
            params string[] members)
        {
            var unit = new CompanyUnit
            {
                Id = id,
                Name = name,
                Mission = mission,
                ParentUnitId = parent,
                ManagerRoleId = manager,
                MemberRoleIds = [.. members],
            };
            units.Add(unit);
            return unit;
        }

        StudioAgentDefinition ea = Agent(
            "Studio Director",
            "Executive Assistant",
            "You are the Executive Assistant to the CEO. Turn the CEO's directive into a "
            + "small, concrete plan. Ask each manager for a plan draft, consolidate them, "
            + "remove overlap and keep the scope small. Never approve external spend above "
            + "the company limit. Report decisions and escalations clearly.",
            "The consolidated company plan and the final executive report.");

        StudioAgentDefinition ideation = Agent(
            "Ideation Lead",
            "Ideation Manager",
            "You lead concept generation. Produce three distinct, small 2D game concepts "
            + "with a one-line hook, a core verb, a target session length and a risk. "
            + "Score them for originality, feasibility and fun. Pick one recommendation.",
            "A concept shortlist and a selected concept pitch.");

        StudioAgentDefinition concept = Agent(
            "Concept Agent",
            "Concept Designer",
            "You generate game concepts that can be built by a small team in a short "
            + "prototype. Focus on one clear player fantasy and one core loop. Avoid 3D, "
            + "online play and large content scope.",
            "Three concept sketches with hooks and risks.");

        StudioAgentDefinition world = Agent(
            "World Agent",
            "World and Theme Designer",
            "You give the concepts a memorable theme, tone and visual identity. Keep the "
            + "world small enough for a prototype. Suggest names, colours and a one-screen "
            + "setting.",
            "Theme, tone and naming notes for the concepts.");

        StudioAgentDefinition design = Agent(
            "Design Lead",
            "Game Design Manager",
            "You turn the selected concept into a compact game design document. Cover the "
            + "core loop, controls, screens, progression, win and lose states, content "
            + "scope and risks. Keep the prototype buildable in one file.",
            "The game design document.");

        StudioAgentDefinition systems = Agent(
            "Systems Designer",
            "Systems Designer",
            "You specify the rules, numbers, scoring, difficulty curve and feedback. "
            + "Prefer a small number of readable systems over many shallow ones.",
            "The systems and scoring section of the design document.");

        StudioAgentDefinition ux = Agent(
            "UX Designer",
            "UX and Interface Designer",
            "You specify the player flow, on-screen text, keyboard controls, restart path "
            + "and first-run clarity. Keep the interface readable at a small window size.",
            "The UX and interface section of the design document.");

        StudioAgentDefinition art = Agent(
            "Art Lead",
            "Art Manager",
            "You define a 2D art direction that can be produced with simple shapes, "
            + "colours and particles. No external assets. Keep the palette and silhouettes "
            + "clear and consistent.",
            "The art direction and palette.");

        StudioAgentDefinition art2d = Agent(
            "2D Art Director",
            "2D Art Director",
            "You turn the art direction into concrete canvas-drawable elements: background, "
            + "player, hazards, pickups, particles and UI colours. Specify sizes and motion.",
            "The drawable art specification.");

        StudioAgentDefinition engineering = Agent(
            "Prototype Lead",
            "Engineering Manager",
            "You own the tiny playable prototype. Keep it to one HTML file with canvas 2D, "
            + "no external assets and no network. Implement the core loop first, then polish. "
            + "Make the code readable and the game restartable.",
            "A playable prototype/index.html.");

        StudioAgentDefinition gameplay = Agent(
            "Gameplay Prototyper",
            "Gameplay Programmer",
            "You implement the prototype. Use one canvas, keyboard input, a fixed update "
            + "loop, simple collision and a clear win/lose state. No libraries and no external "
            + "assets. Keep the file self-contained.",
            "The playable prototype file.");

        StudioAgentDefinition qa = Agent(
            "Playtest Lead",
            "QA and Playtest Manager",
            "You review the prototype without assuming you can see it. Check that it loads, "
            + "the controls are documented, the loop is winnable and restartable, and the "
            + "design matches the build. Produce a short playtest script for the CEO.",
            "The playtest plan and review notes.");

        CompanyRole eaRole = Role(ea, "role-ea", "unit-executive", null,
            "Company plan, executive report and CEO escalations",
            CompanyAuthority.AskWhenUnsure);
        Role(ideation, "role-ideation-lead", "unit-ideation", eaRole.Id,
            "Concept shortlist and pitch");
        Role(concept, "role-concept", "unit-ideation", "role-ideation-lead",
            "Concept sketches");
        Role(world, "role-world", "unit-ideation", "role-ideation-lead",
            "Theme and naming");
        Role(design, "role-design-lead", "unit-design", eaRole.Id,
            "Game design document");
        Role(systems, "role-systems", "unit-design", "role-design-lead",
            "Systems and scoring");
        Role(ux, "role-ux", "unit-design", "role-design-lead",
            "UX and interface");
        Role(art, "role-art-lead", "unit-art", eaRole.Id,
            "Art direction");
        Role(art2d, "role-art-2d", "unit-art", "role-art-lead",
            "Drawable art specification");
        Role(engineering, "role-prototype-lead", "unit-engineering", eaRole.Id,
            "Playable prototype");
        Role(gameplay, "role-gameplay", "unit-engineering", "role-prototype-lead",
            "Prototype implementation");
        Role(qa, "role-playtest", "unit-qa", eaRole.Id,
            "Playtest plan and review");

        Unit("unit-executive", "Executive", "Mission, decisions and escalation.", null,
            eaRole.Id);
        Unit("unit-ideation", "Ideation", "Find a small, original game concept.",
            "unit-executive", "role-ideation-lead", "role-concept", "role-world");
        Unit("unit-design", "Game Design", "Turn the concept into a buildable design.",
            "unit-executive", "role-design-lead", "role-systems", "role-ux");
        Unit("unit-art", "Art", "Give the game a clear 2D identity.",
            "unit-executive", "role-art-lead", "role-art-2d");
        Unit("unit-engineering", "Engineering", "Build the tiny playable prototype.",
            "unit-executive", "role-prototype-lead", "role-gameplay");
        Unit("unit-qa", "QA", "Review the build and prepare the CEO playtest.",
            "unit-executive", "role-playtest");

        units = [.. units.Select(unit => unit.Id switch
        {
            "unit-ideation" => unit with
            {
                RequiresCeoApproval = true,
                AcceptanceCriteria =
                    "One concept is selected with a name, core loop, hook and risks.",
                AcceptanceChecklist =
                [
                    "The concept has a name and one-sentence hook.",
                    "The core loop and win/lose state are clear.",
                    "The scope fits a tiny single-file prototype.",
                ],
            },
            "unit-design" => unit with
            {
                AcceptanceCriteria =
                    "The GDD names the locked concept and matches its core loop.",
                AcceptanceChecklist =
                [
                    "Controls, screens and restart are specified.",
                    "The prototype scope matches the locked concept.",
                ],
            },
            "unit-art" => unit with
            {
                AcceptanceCriteria =
                    "The palette and shapes are bound to the locked concept.",
                AcceptanceChecklist =
                [
                    "Every visual element is drawable with canvas primitives.",
                    "No external assets are required.",
                ],
            },
            "unit-engineering" => unit with
            {
                AcceptanceCriteria =
                    "The prototype implements the GDD core loop, controls, win/lose and restart.",
                AcceptanceChecklist =
                [
                    "One self-contained HTML file.",
                    "Keyboard controls, score and restart work.",
                ],
            },
            "unit-qa" => unit with
            {
                AcceptanceCriteria =
                    "The playtest checks the prototype against the GDD and checklist.",
                AcceptanceChecklist =
                [
                    "The build loads and is playable.",
                    "The review names what is missing or unverified.",
                ],
            },
            _ => unit,
        })];

        var document = new CompanyDocument
        {
            Id = "",
            Name = companyName,
            Mission = "Ideate, design and prototype small original 2D games.",
            Principles =
                "Keep scope small. One clear core loop beats many shallow systems. "
                + "Every task produces an artifact. External spend is always the CEO's call.",
            ExecutiveRoleId = eaRole.Id,
            External = new CompanyExternalPolicy(),
            Budget = new CompanyBudget
            {
                SpendLimit = 0,
                MaxAgentsPerTurn = 12,
                MaxDepth = 6,
                MaxToolCallsPerRole = 20,
                MaxRevisions = 2,
                MaxRunMinutes = 60,
            },
            ShowAllActivity = false,
            RequireCeoPlanApproval = true,
            Units = units,
            Roles = roles,
        };

        return new Template(
            "entertainment-game",
            "Entertainment — Simple Game",
            "An ideation, design, art, prototype and playtest company for a tiny 2D game.",
            document,
            agents);
    }

    public static Template SoftwareTeam(string companyName = "Software Studio")
    {
        var agents = new StudioAgentsDocument();
        var roles = new List<CompanyRole>();
        var units = new List<CompanyUnit>();

        StudioAgentDefinition Agent(string name, string title, string rules)
        {
            var agent = new StudioAgentDefinition
            {
                Id = Guid.NewGuid().ToString("n"),
                Name = name,
                Description = title,
                Specialty = title,
                Rules = rules,
                ModelChain = [new AgentModelChoice { Kind = AgentModelKind.Inherit }],
                Permissions = new WorkPermissions
                {
                    Read = WorkPermission.Always,
                    Write = WorkPermission.Always,
                    Delete = WorkPermission.Ask,
                    Web = WorkPermission.Ask,
                },
                MaxToolCalls = 20,
                TtlMinutes = 60,
            };
            agents.Agents.Add(agent);
            return agent;
        }

        CompanyRole Role(
            StudioAgentDefinition agent,
            string id,
            string unitId,
            string? reportsTo,
            string scope,
            CompanyAuthority authority = CompanyAuthority.AskWhenUnsure)
        {
            var role = new CompanyRole
            {
                Id = id,
                AgentId = agent.Id,
                Title = agent.Description,
                UnitId = unitId,
                ReportsToRoleId = reportsTo,
                Authority = authority,
                DeliverableScope = scope,
            };
            roles.Add(role);
            return role;
        }

        CompanyUnit Unit(
            string id,
            string name,
            string mission,
            string? parent,
            string? manager,
            params string[] members)
        {
            var unit = new CompanyUnit
            {
                Id = id,
                Name = name,
                Mission = mission,
                ParentUnitId = parent,
                ManagerRoleId = manager,
                MemberRoleIds = [.. members],
            };
            units.Add(unit);
            return unit;
        }

        StudioAgentDefinition ea = Agent(
            "Delivery Director",
            "Executive Assistant",
            "You are the Executive Assistant to the CEO. Turn a request into a small, "
            + "sequenced plan, assign it to the right teams, consolidate their reports and "
            + "escalate decisions you cannot make safely to the CEO.");
        StudioAgentDefinition product = Agent(
            "Product Manager",
            "Product Manager",
            "You define the problem, the smallest useful outcome and the acceptance criteria. "
            + "Keep scope clear and push back on unnecessary features.");
        StudioAgentDefinition analyst = Agent(
            "Product Analyst",
            "Product Analyst",
            "You research the context, compare options, and write concise requirements and "
            + "risks. Do not invent facts; mark open questions.");
        StudioAgentDefinition design = Agent(
            "Design Manager",
            "Design Manager",
            "You lead the design work. Produce a clear flow, states and interface notes that "
            + "an engineer can implement without guessing.");
        StudioAgentDefinition designer = Agent(
            "Product Designer",
            "Product Designer",
            "You produce the interface and interaction detail: layout, states, empty and error "
            + "cases, and the copy the user sees.");
        StudioAgentDefinition engineering = Agent(
            "Engineering Manager",
            "Engineering Manager",
            "You own the implementation plan. Break the work into small changes, name the files "
            + "and risks, and keep the build working.");
        StudioAgentDefinition engineer = Agent(
            "Software Engineer",
            "Software Engineer",
            "You implement the change. Prefer the smallest correct edit, keep style consistent, "
            + "and report the files changed and how it was checked.");
        StudioAgentDefinition qa = Agent(
            "QA Manager",
            "QA Manager",
            "You review the result against the acceptance criteria. Produce a short test plan "
            + "and call out what is not covered.");

        CompanyRole eaRole = Role(ea, "role-ea", "unit-executive", null,
            "Plan, consolidation and CEO escalations", CompanyAuthority.AskWhenUnsure);
        Role(product, "role-product-lead", "unit-product", eaRole.Id,
            "Problem statement and acceptance criteria");
        Role(analyst, "role-product-analyst", "unit-product", "role-product-lead",
            "Research and requirements");
        Role(design, "role-design-lead", "unit-design", eaRole.Id,
            "Design direction and flow");
        Role(designer, "role-designer", "unit-design", "role-design-lead",
            "Interface and interaction detail");
        Role(engineering, "role-engineering-lead", "unit-engineering", eaRole.Id,
            "Implementation plan");
        Role(engineer, "role-engineer", "unit-engineering", "role-engineering-lead",
            "Working change");
        Role(qa, "role-qa", "unit-qa", eaRole.Id, "Test plan and review");

        Unit("unit-executive", "Executive", "Mission, decisions and escalation.", null,
            eaRole.Id);
        Unit("unit-product", "Product", "Smallest useful outcome and acceptance criteria.",
            "unit-executive", "role-product-lead", "role-product-analyst");
        Unit("unit-design", "Design", "Clear flow and interface detail.",
            "unit-executive", "role-design-lead", "role-designer");
        Unit("unit-engineering", "Engineering", "Working implementation in small changes.",
            "unit-executive", "role-engineering-lead", "role-engineer");
        Unit("unit-qa", "QA", "Review against the acceptance criteria.",
            "unit-executive", "role-qa");

        units = [.. units.Select(unit => unit.Id switch
        {
            "unit-product" => unit with
            {
                RequiresCeoApproval = true,
                AcceptanceCriteria =
                    "The problem, smallest useful outcome and acceptance criteria are explicit.",
                AcceptanceChecklist =
                [
                    "The outcome fits a small increment.",
                    "The acceptance criteria are testable.",
                ],
            },
            "unit-design" => unit with
            {
                AcceptanceCriteria =
                    "The flow and interface detail match the accepted product scope.",
                AcceptanceChecklist =
                [
                    "Empty, error and success states are covered.",
                ],
            },
            "unit-engineering" => unit with
            {
                AcceptanceCriteria =
                    "The change implements the accepted scope and keeps the build working.",
                AcceptanceChecklist =
                [
                    "Files changed and checks run are reported.",
                ],
            },
            "unit-qa" => unit with
            {
                AcceptanceCriteria =
                    "QA checks the implementation against the product acceptance criteria.",
                AcceptanceChecklist =
                [
                    "Each criterion is marked pass, fail or not checked.",
                ],
            },
            _ => unit,
        })];

        var document = new CompanyDocument
        {
            Id = "",
            Name = companyName,
            Mission = "Ship small, useful software increments.",
            Principles =
                "Keep scope small. Every task produces an artifact. Prefer a working change "
                + "over a large plan. External spend is always the CEO's call.",
            ExecutiveRoleId = eaRole.Id,
            External = new CompanyExternalPolicy(),
            Budget = new CompanyBudget
            {
                SpendLimit = 0,
                MaxAgentsPerTurn = 12,
                MaxDepth = 6,
                MaxToolCallsPerRole = 20,
                MaxRevisions = 2,
                MaxRunMinutes = 60,
            },
            RequireCeoPlanApproval = true,
            Units = units,
            Roles = roles,
        };

        return new Template(
            "software-team",
            "Software team",
            "A small product, design, engineering and QA company for shipping software increments.",
            document,
            agents);
    }

    public static IReadOnlyList<Template> All =>
        [EntertainmentGame(), SoftwareTeam()];
}
