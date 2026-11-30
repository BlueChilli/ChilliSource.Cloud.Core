using System.Threading;
using System.Text.RegularExpressions;

//////////////////////////////////////////////////////////////////////
// ADDINS
//////////////////////////////////////////////////////////////////////

#addin "Cake.FileHelpers&version=4.0.1"
#addin "nuget:?package=Cake.Incubator&version=6.0.0"

#addin "nuget:?package=Newtonsoft.Json"
//////////////////////////////////////////////////////////////////////
// TOOLS
//////////////////////////////////////////////////////////////////////

#tool "nuget:?package=GitReleaseManager&version=0.20.0"
#tool "nuget:?package=GitVersion.CommandLine&version=5.8.1"
using Cake.Common.Build.TeamCity;
using Cake.Core.IO;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
//////////////////////////////////////////////////////////////////////
// ARGUMENTS
//////////////////////////////////////////////////////////////////////

var target = Argument("target", "Default");

if (string.IsNullOrWhiteSpace(target))
{
    target = "Default";
}


//////////////////////////////////////////////////////////////////////
// PREPARATION
//////////////////////////////////////////////////////////////////////

// Should MSBuild & GitLink treat any errors as warnings?
var treatWarningsAsErrors = false;
Func<string, int> GetEnvironmentInteger = name => {
	
	var data = EnvironmentVariable(name);
	int d = 0;
	if(!String.IsNullOrEmpty(data) && int.TryParse(data, out d)) 
	{
		return d;
	} 
	
	return 0;

};

// Azure Pipelines does not expand a variable that was never defined: the literal "$(NAME)" is
// handed to the process instead. Without this, an unconfigured secret reads as non-empty and the
// build fails later with an opaque authentication error rather than naming the missing variable.
Func<string, string> GetSecret = name => {

	var value = EnvironmentVariable(name);

	if (String.IsNullOrWhiteSpace(value) || (value.StartsWith("$(") && value.EndsWith(")")))
	{
		return null;
	}

	return value;

};

// Load json Configuartion
var configFilePath = "./config.json";
JObject config;

if(!FileExists(configFilePath)) {
	
	throw new Exception(string.Format("config.json can not be found at {0}", configFilePath));
}

var configFile = File(configFilePath);

using(var stream = new StreamReader(System.IO.File.OpenRead(configFile.Path.FullPath))) {
	var json = stream.ReadToEnd();
	config = JObject.Parse(json);
};

if(config == null) {
	throw new Exception(string.Format("config.json can not be found at {0}", configFilePath));
}


// Build configuration
var productName = config.Value<string>("productName");
var project = config.Value<string>("projectName");
var local = BuildSystem.IsLocalBuild;
var isTeamCity = BuildSystem.TeamCity.IsRunningOnTeamCity;
var isRunningOnUnix = IsRunningOnUnix();
var isRunningOnWindows = IsRunningOnWindows();
var teamCity = BuildSystem.TeamCity;
var isAzurePipelines = BuildSystem.AzurePipelines.IsRunningOnAzurePipelines;
var isCI = isTeamCity || isAzurePipelines;

// Branch ref. TeamCity publishes Git_Branch, Azure Pipelines publishes BUILD_SOURCEBRANCH.
// Both give a full ref: refs/heads/master, refs/tags/2.0.0, refs/pull/12/merge.
var branch = EnvironmentVariable("Git_Branch");
if (String.IsNullOrEmpty(branch))
{
	branch = EnvironmentVariable("BUILD_SOURCEBRANCH");
}

var isPullRequest = !String.IsNullOrEmpty(branch) && branch.ToLower().Contains("refs/pull");
var isTagged = !String.IsNullOrEmpty(branch) && branch.ToLower().Contains("refs/tags");

// Short branch name, e.g. "master". Empty on tag builds, which carry no branch ref.
var branchName = String.IsNullOrEmpty(branch) || !branch.ToLower().StartsWith("refs/heads/")
	? String.Empty
	: branch.Substring("refs/heads/".Length);

// Repository identity, so forks and unrelated builds never publish packages or releases.
// TeamCity publishes TEAMCITY_PROJECT_NAME; Azure Pipelines publishes BUILD_REPOSITORY_NAME
// as "<owner>/<repo>". Both are matched against projectName in config.json.
var projectName = EnvironmentVariable("TEAMCITY_PROJECT_NAME");
if (String.IsNullOrEmpty(projectName))
{
	var repositoryName = EnvironmentVariable("BUILD_REPOSITORY_NAME");
	projectName = String.IsNullOrEmpty(repositoryName)
		? null
		: repositoryName.Split('/').Last();
}

var isRepository = StringComparer.OrdinalIgnoreCase.Equals(project, projectName);
var buildConfName = EnvironmentVariable("TEAMCITY_BUILDCONF_NAME"); //teamCity.Environment.Build.BuildConfName
var buildNumber = GetEnvironmentInteger("BUILD_NUMBER");

// Release build. TeamCity named its build configuration after the branch; Azure Pipelines has no
// equivalent, so fall back to the branch ref. Tag builds count as release builds by definition:
// PublishRelease requires isReleaseBranch && isTagged.
var isReleaseBranch = StringComparer.OrdinalIgnoreCase.Equals("master", buildConfName)
	|| StringComparer.OrdinalIgnoreCase.Equals("release", buildConfName)
	|| StringComparer.OrdinalIgnoreCase.Equals("master", branchName)
	|| branchName.StartsWith("release", StringComparison.OrdinalIgnoreCase)
	|| isTagged;

var shouldAddLicenseHeader = false;
if(!string.IsNullOrEmpty(EnvironmentVariable("ShouldAddLicenseHeader"))) {
	shouldAddLicenseHeader = bool.Parse(EnvironmentVariable("ShouldAddLicenseHeader"));
}

var githubOwner = config.Value<string>("githubOwner");
var githubRepository = config.Value<string>("githubRepository");
var githubUrl = string.Format("https://github.com/{0}/{1}", githubOwner, githubRepository);
var licenceUrl = string.Format("{0}/blob/master/LICENSE", githubUrl);

// Version
string majorMinorPatch;
string semVersion;
string informationalVersion ;
string nugetVersion;
string buildVersion;

Action SetGitVersionData = () => {

	if(!isPullRequest) {
		var gitVersion = GitVersion();
		majorMinorPatch = gitVersion.MajorMinorPatch;
		semVersion = gitVersion.SemVer;
		informationalVersion = gitVersion.InformationalVersion;
		nugetVersion = gitVersion.NuGetVersion;
		buildVersion = gitVersion.FullBuildMetaData;
	}
	else {
		majorMinorPatch = "1.0.0";
		semVersion = "0";
		informationalVersion ="1.0.0";
		nugetVersion = "1.0.0";
		buildVersion = "alpha";
	}
};

SetGitVersionData();
var copyright = config.Value<string>("copyright");
var authors = config.Value<JArray>("authors").Values<string>().ToList();
var iconUrl = config.Value<string>("iconUrl");
var tags = config.Value<JArray>("tags").Values<string>().ToList();

// Artifacts
var artifactDirectory = "./artifacts/";
// GitReleaseManager runs with ./build as its working directory, so it has to be pointed at
// the repository root or it never finds GitReleaseManager.yaml ("[WRN] Yaml not found").
var repositoryRoot = MakeAbsolute(Directory("../")).FullPath;
var packageWhitelist = config.Value<JArray>("packageWhiteList").Values<string>();

var buildSolution = config.Value<string>("solutionFile");
var configuration = "Release";
// Macros
Func<string> GetMSBuildLoggerArguments = () => {
    return BuildSystem.TeamCity.IsRunningOnTeamCity ? EnvironmentVariable("MsBuildLogger"): null;
};

Action Abort = () => { throw new Exception("A non-recoverable fatal error occurred."); };
Action<string> TestFailuresAbort = testResult => { throw new Exception(testResult); };
Action NonMacOSAbort = () => { throw new Exception("Running on platforms other macOS is not supported."); };

Action<DirectoryPathCollection> PrintDirectories = (directories) => 
{
	foreach(var directory in directories)
	{
		Information("{0}\n", directory);
	}
};

Action<string, string, Exception> WriteErrorLog = (message, identity, ex) => 
{
	if(isTeamCity) 
	{
		teamCity.BuildProblem(message, identity);
		teamCity.WriteStatus(String.Format("{0}", identity), "ERROR", ex.ToString());
		throw ex;
	}
	else {
		throw new Exception(String.Format("task {0} - {1}", identity, message), ex);
	}
};


Func<string, IDisposable> BuildBlock = message => {

	if(BuildSystem.TeamCity.IsRunningOnTeamCity) 
	{
		return BuildSystem.TeamCity.BuildBlock(message);
	}
	
	return null;
	
};

Func<string, IDisposable> Block = message => {

	if(BuildSystem.TeamCity.IsRunningOnTeamCity) 
	{
		BuildSystem.TeamCity.Block(message);
	}

	return null;
};


Action<string> build = (solution) =>
{
    Information("Building {0}", solution);
	using(BuildBlock("Build")) 
	{			
		MSBuild(solution, settings => { 
				settings
				.SetConfiguration(configuration)
	            .WithTarget("restore;pack")
		        .WithProperty("PackageOutputPath",  MakeAbsolute(Directory(artifactDirectory)).ToString())
    			.WithProperty("NoWarn", "1591") // ignore missing XML doc warnings
				.WithProperty("TreatWarningsAsErrors", treatWarningsAsErrors.ToString())
			    .WithProperty("Version", nugetVersion.ToString())
			    .WithProperty("Authors",  "\"" + string.Join(" ", authors) + "\"")
			    .WithProperty("Copyright",  "\"" + copyright + "\"")
			    .WithProperty("PackageProjectUrl",  "\"" + githubUrl + "\"")
			    .WithProperty("PackageIconUrl",  "\"" + iconUrl + "\"")
			    .WithProperty("PackageLicenseUrl",  "\"" + licenceUrl + "\"")
			    .WithProperty("PackageTags",  "\"" + string.Join(" ", tags) + "\"")
			    .WithProperty("PackageReleaseNotes",  "\"" +  string.Format("{0}/releases", githubUrl) + "\"")
			  	.SetVerbosity(Verbosity.Minimal)
				.SetNodeReuse(false);
				
				settings.ToolVersion = MSBuildToolVersion.VS2022;

				var msBuildLogger = GetMSBuildLoggerArguments();
			
				if(!string.IsNullOrEmpty(msBuildLogger)) 
				{
					Information("Using custom MSBuild logger: {0}", msBuildLogger);
					settings.ArgumentCustomization = arguments =>
					arguments.Append(string.Format("/logger:{0}", msBuildLogger));
				}
			});
    };		

};

///////////////////////////////////////////////////////////////////////////////
// SETUP / TEARDOWN
///////////////////////////////////////////////////////////////////////////////
Setup((context) =>
{
    Information("Building version {0} of {1}. (isTagged: {2})", informationalVersion, project, isTagged);

		// Log every flag that gates PublishPackages / CreateRelease / PublishRelease, so a skipped
		// release task can be diagnosed from the build log alone.
		Information(
			@"Environment:
				 CI:              {0}
				 IsLocal:         {1}
				 Branch:          {2}
				 BranchName:      {3}
				 PullRequest:     {4}
				 Tagged:          {5}
				 ReleaseBranch:   {6}
				 Repository:      {7} (detected '{8}', expected '{9}')
				 BuildConfName:   {10}",
				 isTeamCity ? "TeamCity" : isAzurePipelines ? "Azure Pipelines" : "none",
				 local,
				 branch,
				 branchName,
				 isPullRequest,
				 isTagged,
				 isReleaseBranch,
				 isRepository,
				 projectName,
				 project,
				 buildConfName
			);

		if (isCI && !isRepository)
		{
			Warning("Repository not recognised - packages and releases will NOT be published.");
		}

		DeleteFiles("../src/**/*.tmp");
		DeleteFiles("../src/**/*.tmp.*");

		CleanDirectories(GetDirectories("../src/**/obj"));
		CleanDirectories(GetDirectories("../src/**/bin"));		
		CleanDirectory(Directory(artifactDirectory));		
});

// Teardown((context) =>
// {
//     // Executed AFTER the last task.
// });

//////////////////////////////////////////////////////////////////////
// TASKS
//////////////////////////////////////////////////////////////////////

Task("Build")
	.IsDependentOn("AddLicense")
    .Does (() =>
{
    build(buildSolution);
})
.OnError(exception => {
	WriteErrorLog("Build failed", "Build", exception);
});

Task("AddLicense")
	.WithCriteria(() => shouldAddLicenseHeader)
	.Does(() =>{
		var command = isRunningOnWindows ? "sh" : "./license-header-cmd.sh";
		var settings = isRunningOnWindows ? new ProcessSettings { Arguments = "-c \"./license-header-cmd.sh\"", RedirectStandardError = true, RedirectStandardOutput = true } : new ProcessSettings { RedirectStandardError = true, RedirectStandardOutput = true };
		var process  = StartAndReturnProcess(command, settings);		
		process.WaitForExit();

		if (process.GetExitCode() != 0){
			throw new Exception("Adding license failed.");
		}
	})
	.ReportError(exception =>{
		Information("Make sure the bash (sh) directory is set in your environment path.");
	});


var testProject = config.Value<string>("testProjectPath");
Task("RunUnitTests")
    .IsDependentOn("Build")
    .Does(() =>
{
	Information("Running Unit Tests for {0}", buildSolution);
	using(BuildBlock("RunUnitTests")) 
	{
		var settings = new DotNetCoreTestSettings
		{
			Configuration = configuration
		};

		//DotNetCoreTest(settings, testProject,  new XUnit2Settings {
		//	OutputDirectory = artifactDirectory,
        //    XmlReportV1 = false
		//});
	};
});


Task("PublishPackages")	
    .IsDependentOn("RunUnitTests")
    .WithCriteria(() => !local)
    .WithCriteria(() => !isPullRequest)
    .WithCriteria(() => isRepository)
    .Does (() =>
{
	using(BuildBlock("Package"))
	{
		string apiKey;
		string source;

		if (isReleaseBranch && !isTagged)
		{
			// Resolve the API key.
			apiKey = GetSecret("MYGET_APIKEY");
			if (string.IsNullOrEmpty(apiKey))
			{
				throw new Exception("The MYGET_APIKEY environment variable is not defined.");
			}

			source = GetSecret("MYGET_SOURCE");
			if (string.IsNullOrEmpty(source))
			{
				throw new Exception("The MYGET_SOURCE environment variable is not defined.");
			}
		}
		else 
		{
			// Resolve the API key.
			apiKey = GetSecret("NUGET_APIKEY");
			if (string.IsNullOrEmpty(apiKey))
			{
				throw new Exception("The NUGET_APIKEY environment variable is not defined.");
			}

			source = GetSecret("NUGET_SOURCE");
			if (string.IsNullOrEmpty(source))
			{
				throw new Exception("The NUGET_SOURCE environment variable is not defined.");
			}
		}



		// only push whitelisted packages.
		foreach(var package in packageWhitelist)
		{
			// only push the package which was created during this build run.
			var packagePath = artifactDirectory + File(string.Concat(package, ".", nugetVersion, ".nupkg"));

			// Push the package.
			// SkipDuplicate keeps a re-run harmless: when a later task fails and the build is
			// restarted, a version already on the feed is skipped instead of failing with a 409.
			NuGetPush(packagePath, new NuGetPushSettings {
				Source = source,
				ApiKey = apiKey,
				SkipDuplicate = true
			});
		}

	};

  
})
.OnError(exception => {
	WriteErrorLog("publishing packages failed", "PublishPackages", exception);
});

Task("CreateRelease")    
    .IsDependentOn("RunUnitTests")
    .WithCriteria(() => !local)
    .WithCriteria(() => !isPullRequest)
    .WithCriteria(() => isRepository)
    .WithCriteria(() => isReleaseBranch)
    .WithCriteria(() => !isTagged)
    .WithCriteria(() => isRunningOnWindows)
    .Does (() =>
{
	using(BuildBlock("CreateRelease"))
	{
		var username = GetSecret("GITHUB_USERNAME");
		if (string.IsNullOrEmpty(username))
		{
			throw new Exception("The GITHUB_USERNAME environment variable is not defined.");
		}

		var token = GetSecret("GITHUB_TOKEN");
		if (string.IsNullOrEmpty(token))
		{
			throw new Exception("The GITHUB_TOKEN environment variable is not defined.");
		}

		GitReleaseManagerCreate(token, githubOwner, githubRepository, new GitReleaseManagerCreateSettings {
			Milestone         = majorMinorPatch,
			Name              = majorMinorPatch,
			Prerelease        = true,
			TargetCommitish   = "master",
			TargetDirectory   = repositoryRoot
		});
	};

})
.OnError(exception => {
	WriteErrorLog("creating release failed", "CreateRelease", exception);
});

Task("PublishRelease")
    .IsDependentOn("RunUnitTests")
    .WithCriteria(() => !local)
    .WithCriteria(() => !isPullRequest)
    .WithCriteria(() => isRepository)
    .WithCriteria(() => isReleaseBranch)
    .WithCriteria(() => isTagged)
    .WithCriteria(() => isRunningOnWindows)
    .Does (() =>
{
	using(BuildBlock("PublishRelease"))
	{
		var username = GetSecret("GITHUB_USERNAME");
		if (string.IsNullOrEmpty(username))
		{
			throw new Exception("The GITHUB_USERNAME environment variable is not defined.");
		}

		var token = GetSecret("GITHUB_TOKEN");
		if (string.IsNullOrEmpty(token))
		{
			throw new Exception("The GITHUB_TOKEN environment variable is not defined.");
		}

		// only push whitelisted packages.
		foreach(var package in packageWhitelist)
		{
			// only push the package which was created during this build run.
			var packagePath = artifactDirectory + File(string.Concat(package, ".", nugetVersion, ".nupkg"));

			GitReleaseManagerAddAssets(token, githubOwner, githubRepository, majorMinorPatch, packagePath, new GitReleaseManagerAddAssetsSettings { TargetDirectory = repositoryRoot });
		}

		GitReleaseManagerClose(token, githubOwner, githubRepository, majorMinorPatch, new GitReleaseManagerCloseMilestoneSettings { TargetDirectory = repositoryRoot });
	}; 
})
.OnError(exception => {
	WriteErrorLog("updating release assets failed", "PublishRelease", exception);
});

//////////////////////////////////////////////////////////////////////
// TASK TARGETS
//////////////////////////////////////////////////////////////////////

Task("Default")
    .IsDependentOn("CreateRelease")
    .IsDependentOn("PublishPackages")
    .IsDependentOn("PublishRelease")
    .Does (() =>
{

});

// Used to test Setup / Teardown
Task("None")
	.Does(() => {

	});

//////////////////////////////////////////////////////////////////////
// EXECUTION
//////////////////////////////////////////////////////////////////////

RunTarget(target);
