using System.Security.Cryptography;
using Azure.Storage.Blobs;
using Azure.Storage.Sas;
using Microsoft.Azure.Batch;
using Microsoft.Azure.Batch.Auth;
using Microsoft.Azure.Batch.Common;
using System.Reflection;
using System.Globalization;

namespace AcceptanceTestsWebAPI.Utilities;

/// <summary>
/// Handles sending jobs to Azure Cloud Service during APSIM Validation runs.
/// </summary>
public class Azure
{
    private static readonly string AZURE_ACCOUNT_URL = "https://apsimbuildsysbatch.australiaeast.batch.azure.com";
    private static readonly string AZURE_ACCOUNT_NAME = "apsimbuildsysbatch";
    private static readonly string AZURE_STORAGE_ACCOUNT_NAME = "apsimbuildsysstorage";
    private static readonly int NODES_PER_JOB = 30;
    private static readonly string VIRTUAL_MACHINE = "Standard_D4d_v5";
    private static readonly TimeSpan SAS_LIFETIME = TimeSpan.FromMinutes(60);
    private static string _batchKey = "";
    private static string _storageKey = "";

    private static readonly string autoScaleScript =
        $"TimeIntervalMinute = 5;\n" +
        $"MaxNumberNodes = {NODES_PER_JOB};\n" +
        $"NumberCPUPerNode = 2;\n" +
        $"NumberTasks = max($PendingTasks.GetSample(TimeIntervalMinute * 2));\n" +
        $"NumberNodes = NumberTasks == 0 ? 0 : (NumberTasks + 1) / NumberCPUPerNode;\n" +
        $"$TargetDedicatedNodes = min(MaxNumberNodes, NumberNodes);\n" +
        $"$NodeDeallocationOption = taskcompletion;\n";

    public static void Configure(string batchKey, string storageKey)
    {
        _batchKey = batchKey;
        _storageKey = storageKey;
    }

    /// <summary>
    /// Create an return reference to pool.
    /// </summary>
    /// <param name="primaryAccessKey">An Azure primary access key</param>
    /// <param name="poolName">The name of a pool, typical takes the form: PR_NUMBER-COMMIT_SHA e.g. 11569-11a24b </param>
    /// <param name="nodeNumber">The number of nodes to allocate in the pool. If not provided, it will be calculated based on the number of tasks and CPUs per node.</param>
    /// <param name="isAutoscaling">Should the pool be autoscaled?</param>
    /// <param name="vmsize">The name of a Azure VM e.g. Standard_D4d_v5. More information can be found here: https://learn.microsoft.com/en-us/azure/virtual-machines/sizes/overview?tabs=breakdownseries%2Cgeneralsizelist%2Ccomputesizelist%2Cmemorysizelist%2Cstoragesizelist%2Cgpusizelist%2Cfpgasizelist%2Chpcsizelist </param>
    public static void CreatePool(string name)
    {
        //create the pool
        CreatePool(name, true);
    }

    /// <summary>
    /// Create an return reference to pool.
    /// </summary>
    /// <param name="primaryAccessKey">An Azure primary access key</param>
    /// <param name="poolName">The name of a pool, typical takes the form: PR_NUMBER-COMMIT_SHA e.g. 11569-11a24b </param>
    /// <param name="nodeNumber">The number of nodes to allocate in the pool. If not provided, it will be calculated based on the number of tasks and CPUs per node.</param>
    /// <param name="isAutoscaling">Should the pool be autoscaled?</param>
    /// <param name="vmsize">The name of a Azure VM e.g. Standard_D4d_v5. More information can be found here: https://learn.microsoft.com/en-us/azure/virtual-machines/sizes/overview?tabs=breakdownseries%2Cgeneralsizelist%2Ccomputesizelist%2Cmemorysizelist%2Cstoragesizelist%2Cgpusizelist%2Cfpgasizelist%2Chpcsizelist </param>
    public static Uri CreateStorage(string name)
    {
        BlobContainerClient storage = GetStorage(name);
        return CreateUploadSasUri(name, storage);
    }

    /// <summary>
    /// Creates a list of all the jobs to send to the APSIM Acceptance Tests System.
    /// </summary>
    /// <param name="primaryAccessKey">An Azure primary access key</param>
    /// <param name="paths">A list of the paths to include in the job</param>
    /// <param name="envVars">A dictionary representation of the environment variables.</param>
    /// <param name="uniqueJobName">A unique job name</param>
    /// <param name="key">A key one or key two value from an Azure batch account</param>
    /// <param name="prNumber">The pull request number for this acceptance test run.</param>
    /// <param name="poolName">The Azure batch pool name</param>
    public static void CreateJobs(string[] paths, string name, int prNumber)
    {
        string scriptName = "workflow.sh";
        string archiveName = "upload.tar.zst";
        string commandLine = "bash workflow.sh run_validation";
        string storageName = $"{name}-storage";
        string poolName =  $"{name}-pool";

        using BatchClient batchClient = BatchClient.Open(GetBatchCredentials());

        CloudPool pool = batchClient.PoolOperations.ListPools().First(p => p.Id == poolName);

        // check if we have a pool already created.
        if (pool == null)
            throw new ArgumentException($"A pool with the ID {poolName} could not be found");

        string? assemblyDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        if (string.IsNullOrEmpty(assemblyDirectory))
            throw new InvalidOperationException("Could not determine the workflow assembly directory.");

        // Get a time formatted like 2026.9.30-14:30
        string now = DateTime.UtcNow.ToString("yyyy.M.d-HH:mm", CultureInfo.InvariantCulture);

        //Get reference to container which should already be created
        BlobContainerClient storage = GetStorage(name);
        Uri outputContainerUri = CreateUploadSasUri(name, storage);

        //add passwords
        Dictionary<string,string> envVars = new Dictionary<string, string>();
        envVars.Add("TIME", now);
        envVars.Add("PR_NUMBER", prNumber.ToString());
        /*
        envVars.Add("SOYBEAN_PASSWORD", GetOptionalValidationPassword("Soybean") ?? string.Empty);
        envVars.Add("CORNSOY_PASSWORD", GetOptionalValidationPassword("Cornsoy") ?? string.Empty);
        envVars.Add("SWIM_PASSWORD", GetOptionalValidationPassword("Swim") ?? string.Empty);
        envVars.Add("MAIZE_PASSWORD", GetOptionalValidationPassword("Maize") ?? string.Empty);
        envVars.Add("RICE_PASSWORD", GetOptionalValidationPassword("Rice") ?? string.Empty);
        envVars.Add("THINZAR_RYEGRASS_PASSWORD", GetOptionalValidationPassword("ThinzarRyegrass") ?? string.Empty);
        envVars.Add("UOM_WINTER_SPRING_PASSWORD", GetOptionalValidationPassword("UomWinterSpring") ?? string.Empty);
        */

        // Create a cloud task for each aspimx file path.
        int pathIndex = 0;
        List<CloudTask> cloudTasks = new List<CloudTask>();
        foreach (string apsimFilePath in paths)
        {
            List<ResourceFile> resourceFiles = [ResourceFile.FromAutoStorageContainer(storageName, blobPrefix: scriptName), 
                                                ResourceFile.FromAutoStorageContainer(storageName, blobPrefix: archiveName)];
            string cloudTaskName = $"{pathIndex}-{Path.GetFileNameWithoutExtension(apsimFilePath).Replace(" ", "_")}"; // spaces are not allowed.
            string azureApsimFilePath = "/wd/" + apsimFilePath[1..]; // Azure batch nodes runs from within the /wd/ drectory.
            CloudTask cloudTask = new(cloudTaskName, commandLine)
            {
                UserIdentity = new UserIdentity("admin"),
                ResourceFiles = resourceFiles,
                OutputFiles = [CreateDatabaseOutputFile(outputContainerUri, cloudTaskName, apsimFilePath), CreateStdOutOutputFile(outputContainerUri, cloudTaskName)],
                EnvironmentSettings = envVars.Select(e => new EnvironmentSetting(e.Key, e.Value))
                    .Append(new EnvironmentSetting("Path", azureApsimFilePath)) // Path has to be added here so it's unique for each task.
                    .ToList(),
                ExitConditions = new ExitConditions
                {
                    Default = new ExitOptions
                    {
                        DependencyAction = DependencyAction.Satisfy
                    }
                },
            };
            cloudTasks.Add(cloudTask);
            pathIndex++;
        }

        if (cloudTasks.Count != 0)
        {
            // Create an Azure job.
            CloudJob azureJob = batchClient.JobOperations.CreateJob();
            azureJob.Id = name;
            azureJob.PoolInformation = new PoolInformation { PoolId = poolName };
            azureJob.Metadata = CreateValidationJobMetadata(storage.Uri, prNumber.ToString(), envVars["FULL_COMMIT_HASH"]);
            azureJob.OnAllTasksComplete = OnAllTasksComplete.TerminateJob;
            azureJob.UsesTaskDependencies = true;
            azureJob.JobPreparationTask = new JobPreparationTask("bash workflow.sh initialise")
            {
                ResourceFiles = [ResourceFile.FromAutoStorageContainer(storageName, blobPrefix: scriptName)],
                UserIdentity = new UserIdentity("admin")
            };
            azureJob.Commit();

            batchClient.JobOperations.AddTaskAsync(azureJob.Id, cloudTasks).Wait();
            Console.WriteLine($"Azure job {azureJob.Id} submitted; database output container: {storage.Uri}");
            cloudTasks.Clear();
        }
    }

    /// <summary>Resizes a pool by locating a pool with a specific name and applying an autoscal script.</summary>
    /// <param name="primaryAccessKey">An Azure batch account primary access key.</param>
    /// <param name="poolName">The name of the Azure batch pool for this run.</param>
    public static void ResizePool(string name, bool fixedSize)
    {
        CloudPool pool = GetPool(name);
        ResizePoolWithReference(pool, fixedSize);
        pool.Commit();
    }

    /// <summary>Resizes a pool by locating a pool with a specific name and applying an autoscal script.</summary>
    /// <param name="primaryAccessKey">An Azure batch account primary access key.</param>
    /// <param name="poolName">The name of the Azure batch pool for this run.</param>
    private static void ResizePoolWithReference(CloudPool pool, bool fixedSize)
    {
        if (fixedSize)
        {
            pool.AutoScaleEnabled = false;
            pool.TargetDedicatedComputeNodes = NODES_PER_JOB;
        }
        else
        {
            pool.AutoScaleEnabled = true;
            pool.AutoScaleFormula = autoScaleScript;
            pool.AutoScaleEvaluationInterval = TimeSpan.FromMinutes(5);
        }
    }

    private static BatchSharedKeyCredentials GetBatchCredentials()
    {
        if (string.IsNullOrEmpty(_batchKey))
            throw new Exception("Azure Batch Key is not configured");
        
        BatchSharedKeyCredentials batchCredentials = new BatchSharedKeyCredentials(AZURE_ACCOUNT_URL, AZURE_ACCOUNT_NAME, _batchKey);
        return batchCredentials;
    }

    /// <summary>
    /// Creates an Azure container using the given login information and name if it does not already exist.
    /// </summary>
    /// <param name="storageConnectionString">An Azure storage connection string</param>
    /// <param name="storageName">The name of the Azure storage container for this run</param>
    private static void CreatePool(string name, bool preStartNodes)
    {
        using BatchClient batchClient = BatchClient.Open(GetBatchCredentials());

        string poolName =  GetPoolName(name);

        //check if pool exists
        CloudPool? pool = batchClient.PoolOperations.ListPools().FirstOrDefault(p => p.Id == poolName);

        //if pool exists, simple resize
        if (pool != null)
        {
            if (preStartNodes)
                ResizePoolWithReference(pool, true);
            else
                ResizePoolWithReference(pool, false);
            pool.Commit();
            return;
        }

        //if it doesn't, create it        
        ImageReference imageReference = new ImageReference(
            publisher: "Canonical",
            offer: "ubuntu-24_04-lts",
            sku: "server-gen1",
            version: "latest");

        VirtualMachineConfiguration vmConfiguration = new VirtualMachineConfiguration(
            imageReference: imageReference,
            nodeAgentSkuId: "batch.node.ubuntu 24.04");

        pool = batchClient.PoolOperations.CreatePool(
            poolId: poolName,
            virtualMachineSize: VIRTUAL_MACHINE,
            virtualMachineConfiguration: vmConfiguration);
        
        pool.TaskSlotsPerNode = 2;
        string poolPassword = GenerateRandomPassword();
        pool.UserAccounts = new List<UserAccount>
        {
            new("admin", poolPassword, ElevationLevel.Admin),
        };

        if (preStartNodes)
            ResizePoolWithReference(pool, true);
        else
            ResizePoolWithReference(pool, false);
        
        pool.Commit();

        return;
    }

    /// <summary>
    /// Creates an Azure container using the given login information and name if it does not already exist.
    /// </summary>
    /// <param name="storageConnectionString">An Azure storage connection string</param>
    /// <param name="storageName">The name of the Azure storage container for this run</param>
    private static CloudPool GetPool(string name)
    {
        using BatchClient batchClient = BatchClient.Open(GetBatchCredentials());

        string poolName =  GetPoolName(name);

        //check if pool exists, go get it if it does
        CloudPool? pool = batchClient.PoolOperations.ListPools().FirstOrDefault(p => p.Id == poolName);
        if (pool != null)
            return batchClient.PoolOperations.GetPool(poolName);
        else
            throw new Exception($"Tried to fetch pool for {name} with name {poolName} but it does not exist");
    }

    /// <summary>
    /// Creates an Azure container using the given login information and name if it does not already exist.
    /// </summary>
    /// <param name="storageConnectionString">An Azure storage connection string</param>
    /// <param name="storageName">The name of the Azure storage container for this run</param>
    public static BlobContainerClient GetStorage(string name, bool createIfNotExists = true)
    {
        if (string.IsNullOrEmpty(_storageKey))
            throw new Exception("Azure Storage Key is not configured");

        string storageName = GetStorageName(name);
        string storageConnectionString = $"DefaultEndpointsProtocol=https;AccountName={AZURE_STORAGE_ACCOUNT_NAME};AccountKey={_storageKey};EndpointSuffix=core.windows.net";

        BlobContainerClient containerClient = new(storageConnectionString, storageName);
        if (createIfNotExists)
            containerClient.CreateIfNotExists();
        
        return containerClient;
    }

    private static Uri CreateUploadSasUri(string name, BlobContainerClient? container)
    {
        if (container == null)
            container = GetStorage(name);

        DateTimeOffset expiresOn = DateTimeOffset.UtcNow.Add(SAS_LIFETIME);
        BlobSasBuilder sasBuilder = new()
        {
            BlobContainerName = container.Name,
            Resource = "c",
            ExpiresOn = expiresOn,
            Protocol = SasProtocol.Https
        };
        sasBuilder.SetPermissions(BlobContainerSasPermissions.Create | BlobContainerSasPermissions.Write);
        
        return container.GenerateSasUri(sasBuilder);
    }

    /// <summary>
    /// Creates a ContainerName from an AcceptanceJobEntitys' Name.
    /// </summary>
    /// <param name="name"></param>
    /// <returns></returns>
    private static string GetPoolName(string name)
    {
        string containerName = $"{name}-pool";

        // Azure has a hard limit of 63 characters. Make sure it doesn't exceed this limit.
        if (containerName.Length > 63)
            throw new Exception("The Azure pool name contains more than 63 characters.");

        return containerName;
    }

    /// <summary>
    /// Creates a ContainerName from an AcceptanceJobEntitys' Name.
    /// </summary>
    /// <param name="name"></param>
    /// <returns></returns>
    private static string GetStorageName(string name)
    {
        string containerName = $"{name}-storage";

        // Azure has a hard limit of 63 characters. Make sure it doesn't exceed this limit.
        if (containerName.Length > 63)
            throw new Exception("The Azure storage container name contains more than 63 characters.");

        return containerName;
    }

    /// <summary>Creates non-secret metadata identifying the validation outputs.</summary>
    /// <param name="containerUri">URI of the output container without a SAS.</param>
    /// <param name="prNumber">Pull request number.</param>
    /// <param name="commitSha">Full commit SHA.</param>
    private static IList<MetadataItem> CreateValidationJobMetadata(Uri containerUri, string prNumber, string commitSha)
    {
        if (!string.IsNullOrEmpty(containerUri.Query) || !string.IsNullOrEmpty(containerUri.Fragment))
            throw new ArgumentException("The output container URI must not contain credentials.", nameof(containerUri));

        return [
            new MetadataItem("output_container_uri", containerUri.AbsoluteUri),
            new MetadataItem("pull_request_number", prNumber),
            new MetadataItem("commit_sha", commitSha)
        ];
    }

    /// <summary>Creates the Batch upload specification for a task's database.</summary>
    /// <param name="containerUri">Container URI with permission to write output files.</param>
    /// <param name="taskName">Unique Batch task name.</param>
    /// <param name="apsimFilePath">Validation file path relative to the validation root.</param>
    private static OutputFile CreateDatabaseOutputFile(Uri containerUri, string taskName, string apsimFilePath)
    {
        string databasePath = Path.ChangeExtension(apsimFilePath.TrimStart('/'), ".db").Replace('\\', '/');
        if (databasePath.IndexOfAny(['*', '?', '[', ']', '$']) >= 0)
            throw new ArgumentException($"Database path contains characters unsupported by Batch output file patterns: {databasePath}", nameof(apsimFilePath));
        string blobPath = $"databases/{taskName}/{databasePath}";
        return new OutputFile(
            $"ApsimX/{databasePath}",
            new OutputFileDestination(new OutputFileBlobContainerDestination(containerUri.ToString(), blobPath)),
            new OutputFileUploadOptions(OutputFileUploadCondition.TaskCompletion));
    }

    /// <summary>Creates the Batch upload specification for a task's std out file.</summary>
    /// <param name="containerUri">Container URI with permission to write output files.</param>
    /// <param name="taskName">Unique Batch task name.</param>
    private static OutputFile CreateStdOutOutputFile(Uri containerUri, string taskName)
    {
        string blobPath = $"databases/{taskName}/local.stdout.txt";
        return new OutputFile(
            "local.stdout.txt",
            new OutputFileDestination(new OutputFileBlobContainerDestination(containerUri.ToString(), blobPath)),
            new OutputFileUploadOptions(OutputFileUploadCondition.TaskCompletion));
    }

    private static string GenerateRandomPassword(int length = 24)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%^&*()-_=+[]{}";
        byte[] data = RandomNumberGenerator.GetBytes(length);
        char[] password = new char[length];

        for (int i = 0; i < length; i++)
            password[i] = chars[data[i] % chars.Length];

        return new string(password);
    }
}
