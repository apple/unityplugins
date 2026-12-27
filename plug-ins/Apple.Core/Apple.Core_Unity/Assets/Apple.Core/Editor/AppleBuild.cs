#if (UNITY_EDITOR_OSX && (UNITY_IOS || UNITY_TVOS || UNITY_STANDALONE_OSX || UNITY_VISIONOS))
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Callbacks;
using UnityEditor.iOS.Xcode;
using UnityEngine;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Apple.Core
{
    public static class AppleBuild
    {   
        // Helper for logging during development.
        private static void LogDevelopmentMessage(string methodName, string message)
        {
            #if DEVELOPMENT_LOGGING_ENABLED
            Debug.Log($"[AppleBuild.{methodName}] {message}");
            #endif
        }

        /// <summary>
        /// Executes all post-build AppleBuildSteps as structured in the AppleBuildProfile.
        /// </summary>
        [PostProcessBuild(10)]
        public static void OnPostProcessBuild(BuildTarget buildTarget, string generatedProjectPath)
        {
            // Repeat any package identity warnings here. ApplePlugInEnvironment logs them when the package manager reports a
            // change, which can be many recompiles before a build; this is the point at which the absent libraries matter.
            foreach (string diagnostic in ApplePlugInEnvironment.UnrecognizedPackageDiagnostics)
            {
                Debug.LogWarning(diagnostic);
            }

            // TODO: Add management for multiple build profiles.
            var appleBuildProfile = AppleBuildProfile.DefaultProfile();

            #region Begin Post Process

            LogDevelopmentMessage("OnPostProcessBuild", "OnBeginPostProcess begin");
            LogDevelopmentMessage("OnPostProcessBuild", $"Found {appleBuildProfile.buildSteps.Count} build steps.");
            LogDevelopmentMessage("OnPostProcessBuild", $"Outputting to project at path {generatedProjectPath}");

            var processedBuildSteps = new Dictionary<string, bool>();
            foreach (var buildStep in appleBuildProfile.buildSteps)
            {
                if (buildStep.Value.IsEnabled)
                {
                    LogDevelopmentMessage("OnPostProcessBuild", $"OnBeginPostProcess for step: {buildStep.Key}");
                    buildStep.Value.OnBeginPostProcess(appleBuildProfile, buildTarget, generatedProjectPath);

                    processedBuildSteps[buildStep.Key] = true;
                }
                else
                {
                    LogDevelopmentMessage("OnPostProcessBuild", $"Build post process disabled for build step: {buildStep.Key}");
                    processedBuildSteps[buildStep.Key] = false;
                }
            }

            #endregion // Begin Post Process

            #region Process info.plist

            if (appleBuildProfile.AutomateInfoPlist)
            {
                LogDevelopmentMessage("OnPostProcessBuild", "OnProcessInfoPlist begin");

                var infoPlist = new PlistDocument();
                var infoPlistPath = GetInfoPlistPath(buildTarget, generatedProjectPath);
                infoPlist.ReadFromFile(infoPlistPath);

                // Required property which notifies Apple about 3rd party encryption...
                infoPlist.root.SetBoolean("ITSAppUsesNonExemptEncryption", appleBuildProfile.AppUsesNonExemptEncryption);

                string minOSVersionString = string.Empty;
                switch (buildTarget)
                {
                    case BuildTarget.iOS:
                        minOSVersionString = appleBuildProfile.MinimumOSVersion_iOS;
                        break;

                    case BuildTarget.tvOS:
                        minOSVersionString = appleBuildProfile.MinimumOSVersion_tvOS;
                        break;

                    case BuildTarget.StandaloneOSX:
                        minOSVersionString = appleBuildProfile.MinimumOSVersion_macOS;
                        break;

                    case BuildTarget.VisionOS:
                        minOSVersionString = appleBuildProfile.MinimumOSVersion_visionOS;
                        break;

                    default:
                        break;
                }

                if (!string.IsNullOrEmpty(minOSVersionString))
                {
                    infoPlist.root.SetString("LSMinimumSystemVersion", minOSVersionString);
                }

                // Ensure we update keys with our default plist...
                if (appleBuildProfile.DefaultInfoPlist != null)
                {
                    var defaultPlist = new PlistDocument();
                    defaultPlist.ReadFromFile(AssetDatabase.GetAssetPath(appleBuildProfile.DefaultInfoPlist));

                    foreach (var pair in defaultPlist.root.values)
                    {
                        LogDevelopmentMessage("OnPostProcessBuild", $"Setting InfoPlist [{pair.Key}] to [{pair.Value}].");
                        infoPlist.root[pair.Key] = pair.Value;
                    }
                }

                foreach (var buildStep in appleBuildProfile.buildSteps)
                {
                    if (buildStep.Value.IsEnabled)
                    {
                        LogDevelopmentMessage("OnPostProcessBuild", $"OnProcessInfoPlist for step: {buildStep.Key}");
                        buildStep.Value.OnProcessInfoPlist(appleBuildProfile, buildTarget, generatedProjectPath, infoPlist);
                    }
                }

                infoPlist.WriteToFile(infoPlistPath);
            }

            #endregion // Process info.plist

            #region Process Entitlements

            var pbxProject = GetPbxProject(buildTarget, generatedProjectPath);
            var pbxProjectPath = GetPbxProjectPath(buildTarget, generatedProjectPath);

            if (appleBuildProfile.AutomateEntitlements)
            {
                LogDevelopmentMessage("OnPostProcessBuild", "OnProcessEntitlements begin");

                var entitlementsPath = GetEntitlementsPath(buildTarget, generatedProjectPath);
                var entitlements = new PlistDocument();

                if (File.Exists(entitlementsPath))
                {
                    entitlements.ReadFromFile(entitlementsPath);
                }
                else
                {
                    entitlements.Create();
                }

                // Ensure we update keys with our default entitlements
                if (appleBuildProfile.DefaultEntitlements != null)
                {
                    var defaultPlist = new PlistDocument();
                    defaultPlist.ReadFromFile(AssetDatabase.GetAssetPath(appleBuildProfile.DefaultEntitlements));

                    foreach (var pair in defaultPlist.root.values)
                    {
                        LogDevelopmentMessage("OnPostProcessBuild", $"Setting Entitlements [{pair.Key}] to [{pair.Value}].");
                        entitlements.root[pair.Key] = pair.Value;
                    }
                }

                foreach (var buildStep in appleBuildProfile.buildSteps)
                {
                    if (buildStep.Value.IsEnabled)
                    {
                        LogDevelopmentMessage("OnPostProcessBuild", $"OnProcessEntitlements for step: {buildStep.Key}");
                        buildStep.Value.OnProcessEntitlements(appleBuildProfile, buildTarget, generatedProjectPath, entitlements);
                    }
                }

                entitlements.WriteToFile(entitlementsPath);

                FixEntitlementFormatting(entitlementsPath);

                if (pbxProject != null)
                {
                    var entitlementsXCodePath = buildTarget == BuildTarget.StandaloneOSX ? $"{Application.productName}/{Application.productName}.entitlements" : $"{Application.productName}.entitlements";
                    var targetGuid = buildTarget == BuildTarget.StandaloneOSX ? pbxProject.TargetGuidByName(Application.productName) : pbxProject.GetUnityMainTargetGuid();
                    pbxProject.AddBuildProperty(targetGuid, "CODE_SIGN_ENTITLEMENTS", entitlementsXCodePath);

                    LogDevelopmentMessage("OnPostProcessBuild", $"Writing changes to PBXProject {pbxProjectPath}");
                    pbxProject.WriteToFile(pbxProjectPath);
                }
            }

            #endregion // Process Entitlements

            #region Process Frameworks

            LogDevelopmentMessage("OnPostProcessBuild", $"OnProcessFrameworks begin");

            foreach (var buildStep in appleBuildProfile.buildSteps)
            {
                if (buildStep.Value.IsEnabled)
                {
                    LogDevelopmentMessage("OnPostProcessBuild", $"OnProcessFrameworks for step: {buildStep.Key}");
                    buildStep.Value.OnProcessFrameworks(appleBuildProfile, buildTarget, generatedProjectPath, pbxProject);
                }
            }

            if (pbxProject != null)
            {
                string projectRelativeNativeLibraryRoot = AppleNativeLibraryUtility.GetDestinationNativeLibraryFolderRoot(buildTarget);
                pbxProject.AddShellScriptBuildPhase(pbxProject.GetUnityMainTargetGuid(), "Embed Apple Plug-in Libraries", "/bin/sh", GenerateEmbedNativeLibraryShellScript(projectRelativeNativeLibraryRoot));
                pbxProject.WriteToFile(pbxProjectPath);
            }

            #endregion // Process Frameworks

            #region Finalize Post Process

            LogDevelopmentMessage("OnPostProcessBuild", "OnFinalizePostProcess begin");

            foreach (var buildStep in appleBuildProfile.buildSteps)
            {
                if (buildStep.Value.IsEnabled)
                {
                    LogDevelopmentMessage("OnPostProcessBuild", $"OnFinalizePostProcess for step: {buildStep.Key}");
                    buildStep.Value.OnFinalizePostProcess(appleBuildProfile, buildTarget, generatedProjectPath);
                }
            }
            #endregion // Finalize Post Process

            #region Sign Mac App

            if (buildTarget == BuildTarget.StandaloneOSX && !AppleNativeLibraryUtility.IsXcodeProjectGeneratedForMac)
            {
                ResignMacApp(generatedProjectPath);
            }

            #endregion // Sign Mac App

            // TODO: (122199654) Enhance build summary
            string summaryMessage = "[Apple Unity Plug-ins] Build post process complete.\n"
            + $"Built for config: {(ApplePlugInEnvironment.IsDevelopmentBuild ? "Debug" : "Release")}\n"
            + "Processed the following:\n";

            foreach (var key in processedBuildSteps.Keys)
            {
                string currStatus = processedBuildSteps[key] ? "Enabled" : "Disabled";
                summaryMessage += $"- {key}: {currStatus}\n";
            }

            Debug.Log(summaryMessage);
        }

        /// <summary>
        /// Unity's plist modification often adds spaces which cause issue with formatting with the entitlements file.
        /// </summary>
        /// <param name="entitlementsPath"></param>
        private static void FixEntitlementFormatting(string entitlementsPath)
        {
            if (!File.Exists(entitlementsPath))
                return;

            LogDevelopmentMessage("FixEntitlementFormatting", "Fixing entitlements formatting begin");

            var contents = File.ReadAllText(entitlementsPath);

            // We replace any <tag /> with a space and remove the space...
            var matches = Regex.Matches(contents, "<(.*)\\s/>");

            foreach (Match match in matches)
            {
                if (match.Success)
                {
                    contents = contents.Replace(match.Groups[0].Value, $"<{match.Groups[1].Value}/>");
                }
            }

            File.WriteAllText(entitlementsPath, contents);
        }

        /// <summary>
        /// Signs a Mac app that Unity built directly, without an Xcode project, again after the post process has changed it.
        /// </summary>
        /// <remarks>
        /// Unity signs the app ad hoc before post process callbacks run. Rewriting Contents/Info.plist and copying libraries
        /// into Contents/PlugIns afterwards invalidates that signature, and <c>codesign --verify</c> fails on the app.
        /// The app is signed ad hoc again, keeping the identifier, entitlements, requirements and flags of the old signature.
        /// An app without a signature is left as it is, and so is one signed with a certificate, which only its owner can sign again.
        /// </remarks>
        private static void ResignMacApp(string appPath)
        {
            // An executable can carry a signature from the linker alone; only a signed bundle has CodeResources.
            if (!File.Exists($"{appPath}/Contents/_CodeSignature/CodeResources") || RunCodesign($"--display --verbose=2 \"{appPath}\"", out string signatureInfo) != 0)
            {
                LogDevelopmentMessage("ResignMacApp", $"{appPath} is not signed. Skipping.");
                return;
            }

            if (!signatureInfo.Contains("Signature=adhoc"))
            {
                Debug.LogWarning($"[Apple.Core] {appPath} was signed with a certificate before the Apple plug-in post process changed it. Sign it again before distributing it.");
                return;
            }

            // The app can't be signed while code inside it isn't. Libraries copied in after Unity signed the app have
            // whatever signature they were built with, which can be none.
            string plugInsPath = $"{appPath}/Contents/PlugIns";
            if (Directory.Exists(plugInsPath))
            {
                foreach (string bundlePath in Directory.GetDirectories(plugInsPath, "*.bundle"))
                {
                    if (RunCodesign($"--verify \"{bundlePath}\"", out _) != 0)
                    {
                        LogDevelopmentMessage("ResignMacApp", $"Signing {bundlePath} ad hoc.");
                        if (RunCodesign($"--force --sign - \"{bundlePath}\"", out string bundleOutput) != 0)
                        {
                            Debug.LogError($"[Apple.Core] Failed to sign {bundlePath}:\n{bundleOutput}");
                        }
                    }
                }
            }

            LogDevelopmentMessage("ResignMacApp", $"Signing {appPath} ad hoc.");
            if (RunCodesign($"--force --sign - --preserve-metadata=identifier,entitlements,requirements,flags,runtime \"{appPath}\"", out string output) != 0)
            {
                Debug.LogError($"[Apple.Core] Failed to sign {appPath} again after the Apple plug-in post process changed it:\n{output}");
            }
        }

        /// <summary>
        /// Runs /usr/bin/codesign with the given arguments and returns its exit code. Its output, mostly on stderr, goes to <paramref name="output"/>.
        /// </summary>
        private static int RunCodesign(string arguments, out string output)
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo("/usr/bin/codesign", arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (var process = System.Diagnostics.Process.Start(startInfo))
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                output = process.StandardError.ReadToEnd() + stdout.Result;
                process.WaitForExit();
                return process.ExitCode;
            }
        }

        /// <summary>
        /// Returns the path to the info.plist for a given build target and project
        /// </summary>
        public static string GetInfoPlistPath(BuildTarget buildTarget, string pathToBuiltProject)
        {
            if (buildTarget == BuildTarget.StandaloneOSX)
            {
                if (AppleNativeLibraryUtility.IsXcodeProjectGeneratedForMac)
                {
#if UNITY_2020_1_OR_NEWER
                    return $"{pathToBuiltProject}/{Application.productName}/Info.plist";
#else
                    return $"{Path.GetDirectoryName(pathToBuiltProject)}/{Application.productName}/Info.plist";
#endif
                }
                else
                {
                    return $"{pathToBuiltProject}/Contents/Info.plist";
                }
            }
            else
            {
                return $"{pathToBuiltProject}/Info.plist";
            }
        }

        /// <summary>
        /// Returns the path to the entitlements for a given build target and project
        /// </summary>
        public static string GetEntitlementsPath(BuildTarget buildTarget, string pathToBuiltProject)
        {
            if (buildTarget == BuildTarget.StandaloneOSX)
            {
                if (AppleNativeLibraryUtility.IsXcodeProjectGeneratedForMac)
                {
#if UNITY_2020_1_OR_NEWER
                    return $"{pathToBuiltProject}/{Application.productName}/{Application.productName}.entitlements";
#else
                    return $"{Path.GetDirectoryName(pathToBuiltProject)}/{Application.productName}/{Application.productName}.entitlements";
#endif
                }
                else
                {
                    return $"{Path.GetDirectoryName(pathToBuiltProject)}/{Application.productName}.entitlements";
                }
            }
            else
            {
                return $"{pathToBuiltProject}/{Application.productName}.entitlements";
            }
        }

        /// <summary>
        /// Utility method for getting the .pbxproj path for a built project
        /// </summary>
        public static string GetPbxProjectPath(BuildTarget buildTarget, string pathToBuiltProject)
        {
            switch (buildTarget)
            {
                case BuildTarget.iOS:
                case BuildTarget.tvOS:
                case BuildTarget.VisionOS:
                    return PBXProject.GetPBXProjectPath(pathToBuiltProject);
                case BuildTarget.StandaloneOSX:
#if UNITY_2020_1_OR_NEWER
                    return $"{pathToBuiltProject}/{new DirectoryInfo(pathToBuiltProject).Name}.xcodeproj/project.pbxproj";
#else
                    return $"{pathToBuiltProject}/project.pbxproj";
#endif
                default:
                    return null;
            }
        }

        /// <summary>
        /// Utility method for getting the path of the .xcodeproj bundle Unity generated in provided build project path
        /// </summary>
        public static string GetGeneratedXcodeProjectPath(BuildTarget buildTarget, string pathToBuiltProject)
        {
            var pbxProjectPath = GetPbxProjectPath(buildTarget, pathToBuiltProject);
            return pbxProjectPath == null ? null : Path.GetDirectoryName(pbxProjectPath);
        }

        /// <summary>
        /// Utility method for getting a PBXProject object associated with the provided BuildTarget and built project path
        /// </summary>
        public static PBXProject GetPbxProject(BuildTarget buildTarget, string pathToBuiltProject)
        {
            if (buildTarget == BuildTarget.StandaloneOSX && !AppleNativeLibraryUtility.IsXcodeProjectGeneratedForMac)
            {
                return null;
            }

            var proj = new PBXProject();
            proj.ReadFromFile(GetPbxProjectPath(buildTarget, pathToBuiltProject));

            return proj;
        }

        /// <summary>
        /// Allows all AppleBuildSteps in the project to optionally respond to updated exportPlistOptions when called from another build step
        /// </summary>
        public static void ProcessExportPlistOptions(AppleBuildProfile appleBuildProfile, BuildTarget buildTarget, string pathToBuiltProject, PlistDocument exportPlistOptions)
        {
            LogDevelopmentMessage("ProcessExportPlistOptions", "ProcessExportPlistOptions begin");

            foreach (var buildStep in appleBuildProfile.buildSteps)
            {
                if (buildStep.Value.IsEnabled)
                {
                    buildStep.Value.OnProcessExportPlistOptions(appleBuildProfile, buildTarget, pathToBuiltProject, exportPlistOptions);
                }
            }
        }

        /// <summary>
        /// Generates a shell script that is added to the trampoline project as a post-build 'Run Script' phase.
        /// This script embeds linked Apple native plug-in libraries into the final build product.
        /// </summary>
        /// <param name="projectRelativeLibraryPath">The target native library path defined relatively to</param>
        /// <returns></returns>
        private static string GenerateEmbedNativeLibraryShellScript(string projectRelativeNativeLibraryRoot)
        {
            string embedNativeLibraryShellScript = "#  Apple Unity Plug-in Sign & Embed libraries shell script\n"
            + "#  Copyright © 2024 Apple, Inc. All rights reserved.\n"
            + "#  This script is added to the generated Xcode project by the Apple.Core plug-in.\n"
            + "#  Please see AppleBuild.cs in the Apple.Core plug-in for more information.\n"
            + "dstFrameworkFolder=\"$BUILT_PRODUCTS_DIR/$FRAMEWORKS_FOLDER_PATH\"\n"
            + "dstBundleFolder=\"$BUILT_PRODUCTS_DIR/$PLUGINS_FOLDER_PATH\"\n"
            + $"APPLE_PLUGIN_LIBRARY_ROOT=\"$PROJECT_DIR/{projectRelativeNativeLibraryRoot}\"\n"
            + "if [ -d \"$APPLE_PLUGIN_LIBRARY_ROOT\" ]; then\n"
            + "    for folder in \"$APPLE_PLUGIN_LIBRARY_ROOT\"/*; do\n"
            + "        if [ -d \"$folder\" ]; then\n"
            + "            # Debug symbols first: the embed loop below breaks as soon as it embeds a library, and\n"
            + "            # 'Name.framework' sorts before 'Name.framework.dSYM', so a pass inside that loop never\n"
            + "            # sees them. Copy them where Xcode collects dSYMs for the archive; without this, uploading\n"
            + "            # to App Store Connect warns that the archive has no dSYM for each plug-in framework.\n"
            + "            if [ -n \"$DWARF_DSYM_FOLDER_PATH\" ]; then\n"
            + "                for dsym in \"$folder\"/*.dSYM; do\n"
            + "                    if [ -d \"$dsym\" ]; then\n"
            + "                        mkdir -p \"$DWARF_DSYM_FOLDER_PATH\"\n"
            + "                        ditto \"$dsym\" \"$DWARF_DSYM_FOLDER_PATH/$(basename \"$dsym\")\"\n"
            + "                    fi\n"
            + "                done\n"
            + "            fi\n"
            + "            for item in \"$folder\"/*; do\n"
            + "                if [[ \"$item\" = *'.dSYM' ]]; then\n"
            + "                    continue\n"
            + "                elif [[ \"$item\" = *'.framework' ]]; then\n"
            + "                    filename=$(basename \"$item\")\n"
            + "                    echo \"    Embedding Apple plug-in framework $filename\"\n"
            + "                    echo \"      Source: $item\"\n"
            + "                    echo \"      Destination: $dstFrameworkFolder/$filename\"\n"
            + "                    if [ ! -z \"$EXPANDED_CODE_SIGN_IDENTITY\" ]; then\n"
            + "                        echo \"      Code signing identity: $EXPANDED_CODE_SIGN_IDENTITY\"\n"
            + "                        codesign --force --sign $EXPANDED_CODE_SIGN_IDENTITY --timestamp\\=none --generate-entitlement-der \"$item\"\n"
            + "                    fi\n"
            + "                    ditto \"$item\" \"$dstFrameworkFolder/$filename\"\n"
            + "                    break\n"
            + "                elif [[ \"$item\" = *'.bundle' ]]; then\n"
            + "                    filename=$(basename \"$item\")\n"
            + "                    echo \"    Embedding Apple plug-in bundle $filename\"\n"
            + "                    echo \"      Source: $item\"\n"
            + "                    echo \"      Destination: $dstBundleFolder/$filename\"\n"
            + "                    if [ ! -z \"$EXPANDED_CODE_SIGN_IDENTITY\" ]; then\n"
            + "                        echo \"      Code signing identity: $EXPANDED_CODE_SIGN_IDENTITY\"\n"
            + "                        codesign --force --sign $EXPANDED_CODE_SIGN_IDENTITY --timestamp\\=none --generate-entitlement-der \"$item\"\n"
            + "                    fi\n"
            + "                    ditto \"$item\" \"$dstBundleFolder/$filename\"\n"
            + "                    break\n"
            + "                fi\n"
            + "            done\n"
            + "        fi\n"
            + "    done\n"
            + "    echo \"Completed search of libraries in the Apple native plug-in folder root.\"\n"
            + "else\n"
            + "    echo \"No Apple plug-in library path found at '$APPLE_PLUGIN_LIBRARY_ROOT'\"\n"
            + "    echo \"Please build a Development Build in Unity for this script to log more information.\"\n"
            + "    exit 1\n"
            + "fi";

            string debugEmbedNativeLibraryShellScript = "#  Apple Unity Plug-in Sign & Embed libraries shell script\n"
            + "#  Copyright © 2024 Apple, Inc. All rights reserved.\n"
            + "#  This script is added to the generated Xcode project by the Apple.Core plug-in.\n"
            + "#  Please see AppleBuild.cs in the Apple.Core plug-in for more information.\n"
            + "echo \"Debug Apple Unity Plug-in Embed libraries shell script: enhanced output\"\n"
            + "echo \"***********************************************************************\"\n"
            + "dstFrameworkFolder=\"$BUILT_PRODUCTS_DIR/$FRAMEWORKS_FOLDER_PATH\"\n"
            + "dstBundleFolder=\"$BUILT_PRODUCTS_DIR/$PLUGINS_FOLDER_PATH\"\n"
            + "echo \"Embed framework destination folder: $dstFrameworkFolder\"\n"
            + "echo \"Embed bundle destination folder: $dstBundleFolder\"\n"
            + $"APPLE_PLUGIN_LIBRARY_ROOT=\"$PROJECT_DIR/{projectRelativeNativeLibraryRoot}\"\n"
            + "if [ -d \"$APPLE_PLUGIN_LIBRARY_ROOT\" ]; then\n"
            + "    echo \"Found Apple plug-in native library root: $APPLE_PLUGIN_LIBRARY_ROOT\"\n"
            + "    echo \"Iterating through contents.\"\n"
            + "    for folder in \"$APPLE_PLUGIN_LIBRARY_ROOT\"/*; do\n"
            + "        if [ -d \"$folder\" ]; then\n"
            + "            echo \"  Discovered potential plug-in library folder: $folder\"\n"
            + "            echo \"  Iterating through contents.\"\n"
            + "            # Debug symbols first: the embed loop below breaks as soon as it embeds a library, and\n"
            + "            # 'Name.framework' sorts before 'Name.framework.dSYM', so a pass inside that loop never\n"
            + "            # sees them. Copy them where Xcode collects dSYMs for the archive; without this, uploading\n"
            + "            # to App Store Connect warns that the archive has no dSYM for each plug-in framework.\n"
            + "            if [ -n \"$DWARF_DSYM_FOLDER_PATH\" ]; then\n"
            + "                for dsym in \"$folder\"/*.dSYM; do\n"
            + "                    if [ -d \"$dsym\" ]; then\n"
            + "                        mkdir -p \"$DWARF_DSYM_FOLDER_PATH\"\n"
            + "                        ditto \"$dsym\" \"$DWARF_DSYM_FOLDER_PATH/$(basename \"$dsym\")\"\n"
            + "                    fi\n"
            + "                done\n"
            + "            fi\n"
            + "            for item in \"$folder\"/*; do\n"
            + "                echo \"    Found item: $item\"\n"
            + "                echo \"    Checking to see if it's a .framework, if so will embed in destination folder.\"\n"
            + "                if [[ \"$item\" = *'.dSYM' ]]; then\n"
            + "                    echo \"    Debug symbol (.dSYM) file found. Continuing.\"\n"
            + "                    continue\n"
            + "                elif [[ \"$item\" = *'.framework' ]]; then\n"
            + "                    filename=$(basename \"$item\")\n"
            + "                    echo \"    Embedding Apple plug-in framework $filename\"\n"
            + "                    echo \"      Source: $item\"\n"
            + "                    echo \"      Destination: $dstFrameworkFolder/$filename\"\n"
            + "                    if [ ! -z \"$EXPANDED_CODE_SIGN_IDENTITY\" ]; then\n"
            + "                        echo \"      Code signing identity: $EXPANDED_CODE_SIGN_IDENTITY\"\n"
            + "                        codesign --force --sign $EXPANDED_CODE_SIGN_IDENTITY --timestamp\\=none --generate-entitlement-der \"$item\"\n"
            + "                    fi\n"
            + "                    ditto \"$item\" \"$dstFrameworkFolder/$filename\"\n"
            + "                    break\n"
            + "                elif [[ \"$item\" = *'.bundle' ]]; then\n"
            + "                    filename=$(basename \"$item\")\n"
            + "                    echo \"    Embedding Apple plug-in bundle $filename\"\n"
            + "                    echo \"      Source: $item\"\n"
            + "                    echo \"      Destination: $dstBundleFolder/$filename\"\n"
            + "                    if [ ! -z \"$EXPANDED_CODE_SIGN_IDENTITY\" ]; then\n"
            + "                        echo \"      Code signing identity: $EXPANDED_CODE_SIGN_IDENTITY\"\n"
            + "                        codesign --force --sign $EXPANDED_CODE_SIGN_IDENTITY --timestamp\\=none --generate-entitlement-der \"$item\"\n"
            + "                    fi\n"
            + "                    ditto \"$item\" \"$dstBundleFolder/$filename\"\n"
            + "                    break\n"
            + "                fi\n"
            + "            done\n"
            + "        fi\n"
            + "    done\n"
            + "    echo \"Completed search of libraries in the Apple native plug-in folder root.\"\n"
            + "    echo \"If this processing completed with missing or unexpected libraries, please check the following:\"\n"
            + "    echo \" - Ensure your Unity project only includes the Apple Unity Plug-ins that are necessary for your project.\"\n"
            + "    echo \" - Examine Unity console output for build errors.\"\n"
            + "    echo \" - Check the output of the build script (build.py) if you used the script to build and pack the Apple Unity Plug-ins.\"\n"
            + "    echo \" - If you built the native libraries with Xcode or xcodebuild, please ensure that the libraries compiled successfully and were copied into the correct plug-in folders.\"\n"
            + "else\n"
            + "    echo \"No Apple plug-in library path found at '$APPLE_PLUGIN_LIBRARY_ROOT'\"\n"
            + "    echo \"Please check the Unity Editor build output and/or logs for issues and errors.\"\n"
            + "    exit 1\n"
            + "fi";

            return ApplePlugInEnvironment.IsDevelopmentBuild ? debugEmbedNativeLibraryShellScript : embedNativeLibraryShellScript;
        }
    }
}
#endif // (UNITY_EDITOR_OSX && (UNITY_IOS || UNITY_TVOS || UNITY_STANDALONE_OSX || UNITY_VISIONOS))
