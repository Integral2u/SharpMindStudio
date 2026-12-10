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

    public const string RetroArcadeExample =
        "Create a retro 1980s arcade game. One screen, one clear core loop. "
        + "Include a playable single-file HTML build, update the repository README, "
        + "and publish the game to the company repository.";

    public const string SoftwareExample =
        "Ship a small, useful software increment. Include a testable acceptance "
        + "criterion, update the README, and publish the change to the company "
        + "repository.";

    public const string GenericExample =
        "Describe the outcome you want. Include the deliverable, how to verify it, "
        + "and where it should be published.";

    /// <summary>The company's own example, or one inferred from its mission.</summary>
    public static string ExampleDirectiveFor(CompanyDocument company)
    {
        ArgumentNullException.ThrowIfNull(company);
        if (!string.IsNullOrWhiteSpace(company.ExampleDirective))
            return company.ExampleDirective.Trim();

        string mission = company.Mission ?? "";
        if (mission.Contains("arcade", StringComparison.OrdinalIgnoreCase)
            || mission.Contains("game", StringComparison.OrdinalIgnoreCase))
        {
            return RetroArcadeExample;
        }
        if (mission.Contains("software", StringComparison.OrdinalIgnoreCase))
            return SoftwareExample;
        return GenericExample;
    }

    public static Template EntertainmentGame(string companyName = "SharpMind Entertainment")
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
            "You lead concept generation for a retro 1980s arcade company. Produce three "
            + "distinct, small arcade concepts with a one-line hook, a core verb, a target "
            + "session length, a 1980s cabinet feel and a risk. Score them for originality, "
            + "feasibility and fun. Pick one recommendation.",
            "A concept shortlist and a selected arcade concept pitch.");

        StudioAgentDefinition concept = Agent(
            "Concept Agent",
            "Concept Designer",
            "You generate 1980s-style arcade concepts that can be built by a small team in "
            + "a short prototype. Focus on one clear player fantasy and one core loop. "
            + "Think joystick, one screen, score attack, lives and a high-score table. "
            + "Avoid 3D, online play and large content scope.",
            "Three arcade concept sketches with hooks and risks.");

        StudioAgentDefinition world = Agent(
            "World Agent",
            "World and Theme Designer",
            "You give the concepts a memorable retro arcade theme: neon, CRT glow, chrome, "
            + "space, dungeons or synth. Keep the world small enough for a one-screen "
            + "prototype. Suggest names, colours and a cabinet marquee.",
            "Theme, tone and naming notes for the arcade concepts.");

        StudioAgentDefinition design = Agent(
            "Design Lead",
            "Game Design Manager",
            "You turn the selected concept into a compact arcade design document. Cover the "
            + "core loop, keyboard controls, screens, score, lives, difficulty curve, win and "
            + "lose states, restart and one-screen content scope. Keep the prototype "
            + "buildable in one HTML file.",
            "The arcade game design document.");

        StudioAgentDefinition systems = Agent(
            "Systems Designer",
            "Systems Designer",
            "You specify the arcade rules, numbers, scoring, difficulty ramp, lives and "
            + "feedback. Prefer a small number of readable systems over many shallow ones. "
            + "Make the score chase work in a short session.",
            "The systems and scoring section of the design document.");

        StudioAgentDefinition ux = Agent(
            "UX Designer",
            "UX and Interface Designer",
            "You specify the player flow, on-screen text, keyboard controls, high-score "
            + "entry, restart path and first-run clarity. Keep the interface readable at a "
            + "small window size and in the arcade style.",
            "The UX and interface section of the design document.");

        StudioAgentDefinition art = Agent(
            "Art Lead",
            "Art Manager",
            "You define a pixel-friendly 1980s arcade art direction that can be produced "
            + "with simple shapes, colours and particles. No external assets. Use neon and "
            + "CRT accents, a clear silhouette for every entity and a consistent palette.",
            "The arcade art direction and palette.");

        StudioAgentDefinition art2d = Agent(
            "2D Art Director",
            "2D Art Director",
            "You turn the art direction into concrete canvas-drawable elements: starfield, "
            + "background, player, enemies, pickups, particles, score and UI colours. "
            + "Specify sizes and motion in the 1980s arcade style.",
            "The drawable arcade art specification.");

        StudioAgentDefinition engineering = Agent(
            "Prototype Lead",
            "Engineering Manager",
            "You own the tiny playable arcade prototype. Keep it to one HTML file with "
            + "canvas 2D, no external assets and no network. Implement the core loop first, "
            + "then score, lives and polish. When a company repository is connected, write "
            + "the game into the repository games folder. Make the code readable and the "
            + "game restartable.",
            "A playable single-file arcade game.");

        StudioAgentDefinition gameplay = Agent(
            "Gameplay Prototyper",
            "Gameplay Programmer",
            "You implement the arcade prototype. Use one canvas, keyboard input, a fixed "
            + "update loop, simple collision, score, lives and a clear win/lose state. "
            + "No libraries and no external assets. Keep the file self-contained and write "
            + "the build into the repository games folder when one is connected.",
            "The playable arcade game file.");

        StudioAgentDefinition qa = Agent(
            "Playtest Lead",
            "QA and Playtest Manager",
            "You review the arcade build without assuming you can see it. Check that it "
            + "loads, the controls are documented, the loop is winnable and restartable, the "
            + "score works, and the design matches the build. If a repository is connected, "
            + "check the build in the games folder. Produce a short playtest script for the CEO.",
            "The playtest plan and review notes.");

        StudioAgentDefinition release = Agent(
            "Release Manager",
            "Release Manager",
            "You prepare the repository release. Verify the game file is in the games "
            + "folder, update the repository README with the game name, one-line hook, "
            + "controls, how to play and the high-score idea, and add a short release note. "
            + "Do not change the game code. If no repository is connected, write the release "
            + "notes as an artifact instead.",
            "Repository README and release notes.");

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
        Role(release, "role-release", "unit-release", eaRole.Id,
            "Repository README and release notes");

        Unit("unit-executive", "Executive", "Mission, decisions and escalation.", null,
            eaRole.Id);
        Unit("unit-ideation", "Ideation", "Find a small, original 1980s arcade concept.",
            "unit-executive", "role-ideation-lead", "role-concept", "role-world");
        Unit("unit-design", "Game Design", "Turn the concept into a buildable arcade design.",
            "unit-executive", "role-design-lead", "role-systems", "role-ux");
        Unit("unit-art", "Art", "Give the game a clear retro arcade identity.",
            "unit-executive", "role-art-lead", "role-art-2d");
        Unit("unit-engineering", "Engineering", "Build the tiny playable arcade game.",
            "unit-executive", "role-prototype-lead", "role-gameplay");
        Unit("unit-qa", "QA", "Review the build and prepare the CEO playtest.",
            "unit-executive", "role-playtest");
        Unit("unit-release", "Release", "Publish the game and update the repository README.",
            "unit-executive", "role-release");

        units = [.. units.Select(unit => unit.Id switch
        {
            "unit-ideation" => unit with
            {
                RequiresCeoApproval = true,
                AcceptanceCriteria =
                    "One 1980s-style arcade concept is selected with a name, hook, core loop, "
                    + "controls and risks.",
                AcceptanceChecklist =
                [
                    "The concept has a name and one-sentence hook.",
                    "The core loop, score and win/lose state are clear.",
                    "The scope fits a single-file arcade game.",
                    "The concept feels like a 1980s arcade cabinet.",
                ],
            },
            "unit-design" => unit with
            {
                AcceptanceCriteria =
                    "The GDD names the locked arcade concept and matches its core loop.",
                AcceptanceChecklist =
                [
                    "Keyboard controls, score, lives, screens and restart are specified.",
                    "The prototype scope matches the locked concept.",
                ],
            },
            "unit-art" => unit with
            {
                AcceptanceCriteria =
                    "The palette and shapes are bound to the locked arcade concept and "
                    + "evoke a 1980s cabinet.",
                AcceptanceChecklist =
                [
                    "Every visual element is drawable with canvas primitives.",
                    "No external assets are required.",
                    "Neon, CRT or pixel styling is used consistently.",
                ],
            },
            "unit-engineering" => unit with
            {
                AcceptanceCriteria =
                    "The game implements the GDD core loop, controls, score, lives, win/lose "
                    + "and restart, and is written into the repository games folder.",
                AcceptanceChecklist =
                [
                    "One self-contained HTML file.",
                    "Keyboard controls, score, lives and restart work.",
                    "The build is at games/<slug>/index.html when a repository is connected.",
                ],
            },
            "unit-qa" => unit with
            {
                AcceptanceCriteria =
                    "The playtest checks the build against the GDD and the repository file.",
                AcceptanceChecklist =
                [
                    "The build loads and is playable.",
                    "The review names what is missing or unverified.",
                ],
            },
            "unit-release" => unit with
            {
                AcceptanceCriteria =
                    "The repository README names the game, hook and controls, and the game "
                    + "is in the games folder.",
                AcceptanceChecklist =
                [
                    "The game file is present in the games folder.",
                    "The README lists the game, hook, controls and how to play.",
                    "The release note is short and accurate.",
                ],
            },
            _ => unit,
        })];

        var document = new CompanyDocument
        {
            Id = "",
            Name = companyName,
            Mission =
                "Create small, original retro 1980s-style arcade games and publish them "
                + "to the company repository.",
            Principles =
                "Keep scope small. One clear arcade loop beats many shallow systems. "
                + "Every game is a single self-contained HTML file. Keep the repository "
                + "README as an append-only catalogue: add each new game and never remove "
                + "earlier entries. Use the previous QA report when planning the next "
                + "cycle. Every task produces an artifact. External spend is always the "
                + "CEO's call.",
            ExampleDirective = RetroArcadeExample,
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
            Repository = new CompanyRepository
            {
                Enabled = true,
                AutoPublish = false,
            },
            ShowAllActivity = false,
            RequireCeoPlanApproval = true,
            Units = units,
            Roles = roles,
        };

        return new Template(
            "entertainment-game",
            "Entertainment — Retro Arcade",
            "A retro 1980s arcade company: ideation, design, art, prototype, playtest and "
            + "a repository release. Connect a git repository to publish free games.",
            document,
            agents);
    }

    public static Template SoftwareTeam(string companyName = "SharpMind Software")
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
            ExampleDirective = SoftwareExample,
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
